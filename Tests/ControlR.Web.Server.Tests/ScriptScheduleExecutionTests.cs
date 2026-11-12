using ControlR.Libraries.Hosting;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// What makes a schedule safe to run unattended: targets are expanded from groups and tags when the
/// schedule fires, only one server instance gets to run a due schedule, and a device the run could not
/// reach still produces a row saying so instead of an exception or a silent gap.
/// </summary>
public class ScriptScheduleExecutionTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task ResolveDeviceIds_ExpandsGroupsAndTagsAndIgnoresOtherTenantDevices()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Resolve Tenant");
    var otherTenant = await scope.ServiceProvider.CreateTestTenant("Other Resolve Tenant");

    var groupDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var taggedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var foreignDevice = await scope.ServiceProvider.CreateTestDevice(otherTenant.Id);

    var groupId = Guid.NewGuid();
    db.DeviceGroups.Add(new DeviceGroup { Id = groupId, Name = "Ops", TenantId = tenant.Id });
    db.DeviceGroupMembers.Add(new DeviceGroupMember { DeviceId = groupDevice.Id, DeviceGroupId = groupId });

    var tag = new Tag { Id = Guid.NewGuid(), Name = "Nightly", TenantId = tenant.Id };
    db.Tags.Add(tag);

    var tagged = await db.Devices.FirstAsync(x => x.Id == taggedDevice.Id, TestContext.Current.CancellationToken);
    tagged.Tags = [tag];
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var schedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      CreatedById = Guid.NewGuid(),
      ScriptId = Guid.NewGuid(),
      Name = "Resolve me",
      Targets =
      [
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Device, DeviceId = foreignDevice.Id },
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.DeviceGroup, DeviceGroupId = groupId },
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = tag.Id },
      ],
    };

    var resolver = new ScriptScheduleTargetResolver();
    var deviceIds = await resolver.ResolveDeviceIds(db, schedule, TestContext.Current.CancellationToken);

    Assert.Equal(2, deviceIds.Count);
    Assert.Contains(groupDevice.Id, deviceIds);
    Assert.Contains(taggedDevice.Id, deviceIds);
    Assert.DoesNotContain(foreignDevice.Id, deviceIds);
  }

  [Fact]
  public async Task RunAsync_WhenCreatorCannotUseTheTerminal_RecordsUnauthorizedResult()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (tenant, _, scriptId, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Unauthorized Tenant",
      "no-terminal@test.local",
      PermissionPresets.TenantAdministrator);

    await SetDeviceOffline(db, deviceId);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.RunAsync(
      scheduleId,
      "test-instance",
      await ClaimAsync(db, scheduleId, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    Assert.Equal(1, run!.TotalTargets);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.Unauthorized, result.Status);
    Assert.Equal(1, await CountSkipped(db, run.Id));
  }

  [Fact]
  public async Task RunAsync_WhenDeviceIsOffline_RecordsDeviceOfflineInsteadOfThrowing()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (tenant, _, scriptId, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Offline Tenant",
      "offline@test.local",
      PermissionPresets.TenantAdministrator,
      PermissionPresets.DeviceSuperUser);

    await SetDeviceOffline(db, deviceId);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.RunAsync(
      scheduleId,
      "test-instance",
      await ClaimAsync(db, scheduleId, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run!.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.DeviceOffline, result.Status);
    Assert.NotNull(result.FinishedAt);

    // The run reached nothing, so it must not read as a completed run next to the row saying the device
    // was never reached. The name is the row's own copy, which is what keeps it readable after the
    // device is unenrolled.
    var device = await db.Devices
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunStatus.Failed, run.Status);
    Assert.Equal(device.Name, result.DeviceName);
  }

  [Fact]
  public async Task RunAsync_WhenAnotherInstanceHoldsTheClaim_DispatchesNothing()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Stale Instance Tenant",
      "stale@test.local",
      PermissionPresets.TenantAdministrator);

    await ClaimAsync(db, scheduleId, "other-instance");

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.RunAsync(
      scheduleId,
      "test-instance",
      claimToken: 1,
      TestContext.Current.CancellationToken);

    Assert.Null(run);

    Assert.False(await db.ScriptRuns
      .IgnoreQueryFilters()
      .AnyAsync(x => x.ScheduleId == scheduleId, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Sweep_WhenTwoInstancesRaceForOneSchedule_RunsItOnce()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Race Tenant",
      "race@test.local",
      PermissionPresets.TenantAdministrator);

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.NextRunAt = testApp.TimeProvider.GetUtcNow();
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var firstRunner = new RecordingScheduleRunner();
    var secondRunner = new RecordingScheduleRunner();
    var firstService = CreateService(dbFactory, firstRunner, testApp);
    var secondService = CreateService(dbFactory, secondRunner, testApp);

    await firstService.Sweep(TestContext.Current.CancellationToken);
    await secondService.Sweep(TestContext.Current.CancellationToken);

    Assert.Single(firstRunner.Calls.Concat(secondRunner.Calls));

    var claimed = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.Equal(1, claimed.ClaimToken);
    Assert.NotNull(claimed.LastRunAt);
    Assert.True(claimed.NextRunAt > testApp.TimeProvider.GetUtcNow());
  }

  [Fact]
  public async Task Sweep_WhenScheduleIsDisabledAndNothingRequested_SkipsIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Disabled Tenant",
      "disabled@test.local",
      PermissionPresets.TenantAdministrator);

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.IsEnabled = false;
    schedule.NextRunAt = testApp.TimeProvider.GetUtcNow().AddMinutes(-5);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = new RecordingScheduleRunner();
    await CreateService(dbFactory, runner, testApp).Sweep(TestContext.Current.CancellationToken);

    Assert.Empty(runner.Calls);
  }

  private static ScriptScheduleBackgroundService CreateService(
    IDbContextFactory<AppDb> dbFactory,
    IScriptScheduleRunner runner,
    TestApp testApp) =>
    new(
      dbFactory,
      runner,
      testApp.TimeProvider,
      NullLogger<PeriodicBackgroundService>.Instance);

  private static async Task<int> CountSkipped(AppDb db, Guid runId) =>
    await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.Id == runId)
      .Select(x => x.SkippedCount)
      .FirstAsync(TestContext.Current.CancellationToken);

  private static async Task<long> ClaimAsync(AppDb db, Guid scheduleId, string claimedBy)
  {
    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);

    schedule.ClaimedBy = claimedBy;
    schedule.ClaimToken += 1;
    schedule.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return schedule.ClaimToken;
  }

  private async Task<(Tenant Tenant, AppUser User, Guid ScriptId, Guid ScheduleId, Guid DeviceId)> CreateScheduleAsync(
    IServiceScope scope,
    string tenantName,
    string userEmail,
    params string[] presets)
  {
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var tenant = await scope.ServiceProvider.CreateTestTenant(tenantName);
    var user = await scope.ServiceProvider.CreateTestUser(tenant.Id, userEmail, presets);
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var script = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Run.ps1",
      Content = "Write-Host 'hi'",
    };

    db.ScriptDefinitions.Add(script);

    // Saved on its own so the generated id is assigned before the schedule points at it.
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var schedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      CreatedById = user.Id,
      ScriptId = script.Id,
      Name = $"{tenantName} schedule",
      IntervalMinutes = 60,
      TimeoutSeconds = 30,
      IsEnabled = true,
      Targets =
      [
        new ScriptScheduleTarget
        {
          TenantId = tenant.Id,
          Kind = ScriptScheduleTargetKind.Device,
          DeviceId = device.Id,
        },
      ],
    };

    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return (tenant, user, script.Id, schedule.Id, device.Id);
  }

  private static async Task SetDeviceOffline(AppDb db, Guid deviceId)
  {
    await db.Devices
      .Where(x => x.Id == deviceId)
      .ExecuteUpdateAsync(
        setters => setters
          .SetProperty(x => x.IsOnline, false)
          .SetProperty(x => x.ConnectionId, string.Empty),
        TestContext.Current.CancellationToken);
  }

  /// <summary>
  /// Stands in for execution so a claim test observes who was handed the schedule rather than what a
  /// device did.
  /// </summary>
  private sealed class RecordingScheduleRunner : IScriptScheduleRunner
  {
    public List<(Guid ScheduleId, string ClaimedBy, long ClaimToken)> Calls { get; } = [];

    public Task<ScriptRun?> RunAsync(
      Guid scheduleId,
      string claimedBy,
      long claimToken,
      CancellationToken cancellationToken)
    {
      Calls.Add((scheduleId, claimedBy, claimToken));
      return Task.FromResult<ScriptRun?>(null);
    }
  }
}
