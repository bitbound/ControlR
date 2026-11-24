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
/// A miss is a last attempt that never reached a successful execution (offline, lost dispatch, or timeout);
/// a script that ran and failed is not re-run. At most one run per schedule is dispatched, coalescing missed
/// windows to the latest, and the spooled results drain before this is called so a late success is not re-run.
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

      // A successful or failed execution means the script ran; an in-flight row means a run is already
      // pending. Only a device that never got a result, or whose last attempt did not run, is owed a catch-up.
      if (latestStatus is null or
        ScriptRunResultStatus.DeviceOffline or
        ScriptRunResultStatus.NoResponse or
        ScriptRunResultStatus.TimedOut)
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