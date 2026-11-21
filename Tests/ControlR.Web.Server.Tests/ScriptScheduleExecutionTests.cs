using ControlR.Libraries.Hosting;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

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
  public async Task RunAsync_TagTarget_SkipsDeviceTheCreatorMayNotExecuteOn()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Tag Skip Tenant");
    var creator = await scope.ServiceProvider.CreateTestUser(tenant.Id, "creator@test.local", PermissionPresets.TenantAdministrator);

    var allowedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var deniedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var tag = new Tag { Id = Guid.NewGuid(), Name = "Nightly", TenantId = tenant.Id };
    db.Tags.Add(tag);
    foreach (var deviceId in new[] { allowedDevice.Id, deniedDevice.Id })
    {
      var device = await db.Devices.FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
      device.Tags = [tag];
    }
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var script = new ScriptDefinition { TenantId = tenant.Id, Name = "Run.ps1", Content = "Write-Host 'hi'" };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var schedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      CreatedById = creator.Id,
      ScriptId = script.Id,
      Name = "Tag schedule",
      IntervalMinutes = 60,
      TimeoutSeconds = 30,
      IsEnabled = true,
      Targets =
      [
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = tag.Id },
      ],
    };
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await SetDeviceOffline(db, allowedDevice.Id);
    await SetDeviceOffline(db, deniedDevice.Id);

    // The tag resolves to both devices at dispatch, but the creator may execute scripts on only one.
    await SeedDeviceGrant(scope, creator.Id, tenant.Id, allowedDevice.Id, PermissionNames.DeviceScriptExecute);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(
      schedule.Id,
      "test-instance",
      await Claim(db, schedule.Id, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    Assert.Equal(2, run!.TotalTargets);

    var results = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken);

    Assert.Equal(2, results.Count);
    var allowed = results.Single(x => x.DeviceId == allowedDevice.Id);
    var denied = results.Single(x => x.DeviceId == deniedDevice.Id);

    // The reachable device passes authorization and is reported offline. The other is refused before
    // dispatch, so a tag never spends device access the creator does not hold.
    Assert.Equal(ScriptRunResultStatus.DeviceOffline, allowed.Status);
    Assert.Equal(ScriptRunResultStatus.Unauthorized, denied.Status);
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

    await Claim(db, scheduleId, "other-instance");

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(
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
    var run = await runner.Run(
      scheduleId,
      "test-instance",
      await Claim(db, scheduleId, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    Assert.Equal(1, run!.TotalTargets);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.Unauthorized, result.Status);
    Assert.Equal(1, await CountSkipped(db, run.Id));

    // The row is readable with schedule-read alone, so it carries a caller-safe message rather than
    // the evaluation's denial reason, which names permission sources and scopes.
    Assert.Equal(
      "The schedule's creator does not have permission to run commands on this device.",
      result.Reason);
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
    var run = await runner.Run(
      scheduleId,
      "test-instance",
      await Claim(db, scheduleId, "test-instance"),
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
  public async Task RunAsync_WhenNoTargetsResolve_FailsTheRun()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, _, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Empty Tenant",
      "empty@test.local",
      PermissionPresets.TenantAdministrator);

    // Unenrolling the only target leaves the schedule with nothing to reach. A green Completed run
    // would hide that it stopped reaching anything.
    var device = await db.Devices.FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    db.Devices.Remove(device);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(
      scheduleId,
      "test-instance",
      await Claim(db, scheduleId, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    Assert.Equal(0, run!.TotalTargets);
    Assert.Equal(ScriptRunStatus.Failed, run.Status);
    Assert.NotNull(run.FinishedAt);
  }

  [Fact]
  public async Task RunAsync_WhenTheCreatorIsLockedOut_RecordsTheLockoutReason()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, user, _, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Lockout Tenant",
      "locked-out@test.local",
      PermissionPresets.TenantAdministrator);

    await SetDeviceOffline(db, deviceId);

    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
    var creator = await userManager.FindByIdAsync(user.Id.ToString());
    Assert.NotNull(creator);
    await userManager.SetLockoutEnabledAsync(creator!, true);
    await userManager.SetLockoutEndDateAsync(creator!, DateTimeOffset.UtcNow.AddHours(1));

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(
      scheduleId,
      "test-instance",
      await Claim(db, scheduleId, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run!.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.Unauthorized, result.Status);
    Assert.Equal("The schedule's creator is locked out.", result.Reason);

    // A lockout can end, so the schedule keeps its cadence instead of being disabled.
    var schedule = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.True(schedule.IsEnabled);
  }

  [Fact]
  public async Task RunAsync_WhenTheCreatorNoLongerExists_DisablesTheSchedule()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Orphan Tenant",
      "orphan@test.local",
      PermissionPresets.TenantAdministrator);

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.CreatedById = Guid.NewGuid();
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(
      scheduleId,
      "test-instance",
      await Claim(db, scheduleId, "test-instance"),
      TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    // A creator that is gone for good would otherwise keep the schedule firing every interval only
    // to record Unauthorized rows, with nothing in the list saying why.
    var orphaned = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.False(orphaned.IsEnabled);
    Assert.Null(orphaned.NextRunAt);
  }

  [Fact]
  public async Task Sweep_FinalizesRunsStrandedByALostClaim()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Stranded Tenant",
      "stranded@test.local",
      PermissionPresets.TenantAdministrator);

    var now = testApp.TimeProvider.GetUtcNow();
    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);

    // The schedule moved on to a newer claim with a live lease. The run written under the old token
    // has no holder left to finalize it, while the run under the current token is still being worked.
    schedule.ClaimedBy = "new-instance";
    schedule.ClaimToken = 2;
    schedule.ClaimExpiresAt = now.AddMinutes(5);
    schedule.NextRunAt = now.AddHours(1);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    db.ScriptRuns.Add(new ScriptRun
    {
      TenantId = schedule.TenantId,
      ScheduleId = scheduleId,
      StartedAt = now.AddMinutes(-15),
      Status = ScriptRunStatus.InProgress,
      TotalTargets = 1,
      ScheduleClaimToken = 1,
    });
    db.ScriptRuns.Add(new ScriptRun
    {
      TenantId = schedule.TenantId,
      ScheduleId = scheduleId,
      StartedAt = now.AddMinutes(-1),
      Status = ScriptRunStatus.InProgress,
      TotalTargets = 1,
      ScheduleClaimToken = 2,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await CreateService(dbFactory, new RecordingScheduleRunner(), testApp)
      .Sweep(TestContext.Current.CancellationToken);

    var runs = await db.ScriptRuns
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.ScheduleId == scheduleId)
      .OrderBy(x => x.ScheduleClaimToken)
      .ToListAsync(TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunStatus.Canceled, runs[0].Status);
    Assert.NotNull(runs[0].FinishedAt);
    Assert.Equal(ScriptRunStatus.InProgress, runs[1].Status);
    Assert.Null(runs[1].FinishedAt);
  }

  [Fact]
  public async Task Sweep_RunsClaimedSchedulesConcurrently()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, firstId, _) = await CreateScheduleAsync(
      scope,
      "Concurrent Tenant A",
      "concurrent-a@test.local",
      PermissionPresets.TenantAdministrator);
    var (_, _, _, secondId, _) = await CreateScheduleAsync(
      scope,
      "Concurrent Tenant B",
      "concurrent-b@test.local",
      PermissionPresets.TenantAdministrator);

    foreach (var scheduleId in new[] { firstId, secondId })
    {
      var schedule = await db.ScriptSchedules.FirstAsync(
        x => x.Id == scheduleId,
        TestContext.Current.CancellationToken);
      schedule.NextRunAt = testApp.TimeProvider.GetUtcNow();
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // A serial loop never starts the second run until the first is released, so BothStarted would
    // time out. Concurrent dispatch starts both while neither has finished.
    var runner = new GatedScheduleRunner();
    var sweep = CreateService(dbFactory, runner, testApp).Sweep(TestContext.Current.CancellationToken);

    await runner.BothStarted.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    runner.Release();
    await sweep;

    Assert.Contains(firstId, runner.Calls);
    Assert.Contains(secondId, runner.Calls);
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

  [Fact]
  public async Task Sweep_WhenTheClaimBatchTakesTime_StampsEachClaimWithItsOwnInstant()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, firstId, _) = await CreateScheduleAsync(
      scope,
      "Drift Tenant A",
      "drift-a@test.local",
      PermissionPresets.TenantAdministrator);
    var (_, _, _, secondId, _) = await CreateScheduleAsync(
      scope,
      "Drift Tenant B",
      "drift-b@test.local",
      PermissionPresets.TenantAdministrator);

    // Postgres keeps microseconds, so the fixture is truncated to what round-trips exactly.
    var dueAt = testApp.TimeProvider.GetUtcNow();
    dueAt = dueAt.AddTicks(-(dueAt.Ticks % TimeSpan.TicksPerMicrosecond));

    foreach (var scheduleId in new[] { firstId, secondId })
    {
      var schedule = await db.ScriptSchedules.FirstAsync(
        x => x.Id == scheduleId,
        TestContext.Current.CancellationToken);
      schedule.NextRunAt = dueAt;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // A clock that moves while the batch is claimed stands in for slow claim writes. One timestamp
    // shared by the whole batch would stamp both schedules with the sweep's start instead.
    var clock = new FakeTimeProvider(dueAt) { AutoAdvanceAmount = TimeSpan.FromSeconds(2) };
    await CreateService(dbFactory, new RecordingScheduleRunner(), clock)
      .Sweep(TestContext.Current.CancellationToken);

    var claimed = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == firstId || x.Id == secondId)
      .ToListAsync(TestContext.Current.CancellationToken);

    Assert.All(claimed, s => Assert.NotNull(s.LastRunAt));
    Assert.NotEqual(claimed[0].LastRunAt, claimed[1].LastRunAt);
    Assert.All(claimed, s =>
      Assert.Equal(s.LastRunAt!.Value.AddMinutes(s.IntervalMinutes), s.NextRunAt));
  }

  [Fact]
  public async Task Sweep_WhenTheRunnerThrows_RestoresTheScheduleForTheNextTick()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Failed Run Tenant",
      "failed-run@test.local",
      PermissionPresets.TenantAdministrator);

    // Postgres keeps microseconds, so the fixture is truncated to what round-trips exactly.
    var dueAt = testApp.TimeProvider.GetUtcNow();
    dueAt = dueAt.AddTicks(-(dueAt.Ticks % TimeSpan.TicksPerMicrosecond));

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.NextRunAt = dueAt;
    schedule.RunOnDemand = true;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await CreateService(dbFactory, new ThrowingScheduleRunner(), testApp)
      .Sweep(TestContext.Current.CancellationToken);

    // The failed claim is put back the way it was found, so the next tick retries the window and
    // the run-now request instead of hiding both behind an advanced LastRunAt and a held lease.
    var restored = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.Null(restored.ClaimedBy);
    Assert.Null(restored.ClaimExpiresAt);
    Assert.Equal(dueAt, restored.NextRunAt);
    Assert.Null(restored.LastRunAt);
    Assert.True(restored.RunOnDemand);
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

  private static async Task<long> Claim(AppDb db, Guid scheduleId, string claimedBy)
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

  private static async Task<int> CountSkipped(AppDb db, Guid runId) =>
    await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.Id == runId)
      .Select(x => x.SkippedCount)
      .FirstAsync(TestContext.Current.CancellationToken);

  private static ScriptScheduleBackgroundService CreateService(
    IDbContextFactory<AppDb> dbFactory,
    IScriptScheduleRunner runner,
    TestApp testApp) =>
    CreateService(dbFactory, runner, testApp.TimeProvider);

  private static ScriptScheduleBackgroundService CreateService(
    IDbContextFactory<AppDb> dbFactory,
    IScriptScheduleRunner runner,
    TimeProvider timeProvider) =>
    new(
      dbFactory,
      runner,
      timeProvider,
      NullLogger<PeriodicBackgroundService>.Instance);

  private static async Task SeedDeviceGrant(
    IServiceScope scope,
    Guid userId,
    Guid tenantId,
    Guid deviceId,
    string permissionName)
  {
    using var grantScope = scope.ServiceProvider.CreateScope();
    await using var db = grantScope.ServiceProvider.GetRequiredService<AppDb>();
    db.PermissionAssignments.Add(PermissionAssignment.CreateGrant(
      PermissionPrincipalKind.User,
      userId,
      permissionName,
      PermissionScopeKind.Device,
      deviceId,
      tenantId,
      new PrincipalDescriptor(PrincipalType.User, userId, tenantId, "test")));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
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

  /// <summary>
  /// Holds every run open until released, so a sweep test can observe that two claimed schedules are
  /// executing at the same time rather than one after the other.
  /// </summary>
  private sealed class GatedScheduleRunner : IScriptScheduleRunner
  {
    private readonly TaskCompletionSource _bothStarted = new();
    private readonly TaskCompletionSource _release = new();

    public Task BothStarted => _bothStarted.Task;
    public List<Guid> Calls { get; } = [];

    public void Release() => _release.TrySetResult();

    public async Task<ScriptRun?> Run(
      Guid scheduleId,
      string claimedBy,
      long claimToken,
      CancellationToken cancellationToken)
    {
      lock (Calls)
      {
        Calls.Add(scheduleId);
        if (Calls.Count == 2)
        {
          _bothStarted.TrySetResult();
        }
      }

      await _release.Task;
      return null;
    }
  }

  /// <summary>
  /// Stands in for execution so a claim test observes who was handed the schedule rather than what a
  /// device did.
  /// </summary>
  private sealed class RecordingScheduleRunner : IScriptScheduleRunner
  {
    public List<(Guid ScheduleId, string ClaimedBy, long ClaimToken)> Calls { get; } = [];

    public Task<ScriptRun?> Run(
      Guid scheduleId,
      string claimedBy,
      long claimToken,
      CancellationToken cancellationToken)
    {
      Calls.Add((scheduleId, claimedBy, claimToken));
      return Task.FromResult<ScriptRun?>(null);
    }
  }

  /// <summary>
  /// Fails every run so a sweep test observes what happens to the claim when the runner throws.
  /// </summary>
  private sealed class ThrowingScheduleRunner : IScriptScheduleRunner
  {
    public Task<ScriptRun?> Run(
      Guid scheduleId,
      string claimedBy,
      long claimToken,
      CancellationToken cancellationToken) =>
      throw new InvalidOperationException("The runner failed.");
  }
}
