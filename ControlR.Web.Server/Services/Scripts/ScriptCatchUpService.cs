using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.Scripts;

public interface IScriptCatchUpService
{
  Task RunMissedForDevice(Guid deviceId, Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Runs the latest missed window for a device that just came online, for schedules that opted into catch-up.
/// Only a device that was offline at the last attempt, or has no result at all, is re-run. A lost dispatch or
/// timeout may still have a spooled result on the way, so it is left to the next scheduled run rather than
/// risk running a script twice. A script that ran and failed is not re-run. At most one run per schedule is
/// dispatched, coalescing missed windows to the latest.
/// </summary>
public sealed class ScriptCatchUpService(
  IDbContextFactory<AppDb> dbContextFactory,
  IScriptScheduleTargetResolver targetResolver,
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  IServiceScopeFactory scopeFactory,
  TimeProvider timeProvider,
  ILogger<ScriptCatchUpService> logger) : IScriptCatchUpService
{
  private static readonly TimeSpan _uploadGrace = TimeSpan.FromMinutes(5);

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<ScriptCatchUpService> _logger = logger;
  private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task RunMissedForDevice(Guid deviceId, Guid tenantId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var device = await db.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.Id == deviceId && x.TenantId == tenantId, cancellationToken);

    if (device is null || !device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
    {
      return;
    }

    var schedules = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == tenantId && x.IsEnabled && x.CatchUpMissedRuns && x.LastRunAt != null)
      .ToListAsync(cancellationToken);

    foreach (var schedule in schedules)
    {
      var deviceIds = await _targetResolver.ResolveDeviceIds(db, schedule, cancellationToken);
      if (!deviceIds.Contains(deviceId))
      {
        continue;
      }

      var latestStatus = await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.DeviceId == deviceId && x.Run!.ScheduleId == schedule.Id)
        .OrderByDescending(x => x.StartedAt)
        .Select(x => (ScriptRunResultStatus?)x.Status)
        .FirstOrDefaultAsync(cancellationToken);

      // Only re-run when the last attempt clearly never executed: the device was offline, or there is no
      // result at all. A lost dispatch or timeout might still have a spooled result on the way, so
      // re-running it could duplicate a script that already ran. Those wait for the next scheduled run.
      if (latestStatus is null or ScriptRunResultStatus.DeviceOffline)
      {
        await DispatchCatchUp(db, schedule, device, cancellationToken);
      }
    }
  }

  private async Task DispatchCatchUp(
    AppDb db,
    ScriptSchedule schedule,
    Device device,
    CancellationToken cancellationToken)
  {
    var script = await db.ScriptDefinitions
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == schedule.ScriptId && x.TenantId == schedule.TenantId)
      .Select(x => new { x.Content, x.TimeoutSeconds })
      .FirstOrDefaultAsync(cancellationToken);

    if (script is null)
    {
      return;
    }

    var creator = await db.Users
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == schedule.CreatedById, cancellationToken);

    if (creator is null || creator.TenantId != schedule.TenantId)
    {
      return;
    }

    using var scope = _scopeFactory.CreateScope();
    var deviceAuthorization = scope.ServiceProvider.GetRequiredService<IDeviceAuthorizationService>();
    var decision = await deviceAuthorization.EvaluateScriptExecute(creator, device, "script-catchup", cancellationToken);
    if (!decision.Allowed)
    {
      return;
    }

    var now = _timeProvider.GetUtcNow();
    var run = new ScriptRun
    {
      TenantId = schedule.TenantId,
      ScheduleId = schedule.Id,
      StartedAt = now,
      Status = ScriptRunStatus.InProgress,
      TotalTargets = 1,
      DispatchCompleted = true,
      ScheduleClaimToken = schedule.ClaimToken,
    };
    db.ScriptRuns.Add(run);
    await db.SaveChangesAsync(cancellationToken);

    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = schedule.TenantId,
      RunId = run.Id,
      DeviceId = device.Id,
      DeviceName = device.Name,
      StartedAt = now,
      Status = ScriptRunResultStatus.Dispatched,
      ExecutionId = ScriptExecutionIds.For(run.Id, device.Id),
      Deadline = now.AddSeconds(script.TimeoutSeconds).Add(_uploadGrace),
    });
    await db.SaveChangesAsync(cancellationToken);

    try
    {
      await _agentHub.Clients.Client(device.ConnectionId).DispatchScript(
        new ScriptDispatchRequestDto(run.Id, script.Content, script.TimeoutSeconds));
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogWarning(ex, "Failed to dispatch catch-up run to device {DeviceId}.", device.Id);
    }
  }
}