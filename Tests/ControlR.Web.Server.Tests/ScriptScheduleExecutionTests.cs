using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Hosting;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Extensions.Database;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// What makes a schedule safe to run unattended: targets are expanded from groups and tags when the
/// schedule fires, only one server instance gets to run a due schedule, and a device the run could not
/// reach still produces a row saying so instead of an exception or a silent gap.
/// </summary>
public class ScriptScheduleExecutionTests(ITestOutputHelper testOutput)
{
  /// <summary>
  /// A zone id absent from the IANA and Windows tables, so it fails to resolve on every operating system.
  /// </summary>
  private const string UnusableTimeZoneId = "Nowhere/No_Such_Zone";

  private readonly ITestOutputHelper _testOutput = testOutput;

  [Theory]
  [InlineData(FilterMatchMode.All, 1)]
  [InlineData(FilterMatchMode.Any, 4)]
  public async Task ResolveDeviceIds_AppliesMatchModeToEveryTarget(FilterMatchMode matchMode, int expectedCount)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Combine Tenant");
    var customer = new Customer { TenantId = tenant.Id, Name = "Acme" };
    var prodTag = new Tag { Id = Guid.NewGuid(), Name = "Prod", TenantId = tenant.Id };
    var nightlyTag = new Tag { Id = Guid.NewGuid(), Name = "Nightly", TenantId = tenant.Id };
    db.Customers.Add(customer);
    db.Tags.AddRange(prodTag, nightlyTag);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var both = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var customerOnly = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var oneTagOnly = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var otherTagOnly = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    await SetCustomer(db, both.Id, customer.Id);
    await SetCustomer(db, customerOnly.Id, customer.Id);
    await SetCustomer(db, oneTagOnly.Id, customer.Id);
    await SetTag(db, both.Id, prodTag, nightlyTag);
    await SetTag(db, oneTagOnly.Id, prodTag);
    await SetTag(db, otherTagOnly.Id, prodTag);

    List<ScriptScheduleTarget> targets =
    [
      new() { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Customer, CustomerId = customer.Id },
      new() { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = prodTag.Id },
      new() { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = nightlyTag.Id },
    ];

    var resolver = new ScriptScheduleTargetResolver();
    var deviceIds = await resolver.ResolveDeviceIds(
      db, tenant.Id, targets, matchMode, TestContext.Current.CancellationToken);

    Assert.Equal(expectedCount, deviceIds.Count);
    Assert.Contains(both.Id, deviceIds);
    Assert.Equal(matchMode == FilterMatchMode.Any, deviceIds.Contains(customerOnly.Id));
    Assert.Equal(matchMode == FilterMatchMode.Any, deviceIds.Contains(oneTagOnly.Id));
    Assert.Equal(matchMode == FilterMatchMode.Any, deviceIds.Contains(otherTagOnly.Id));
  }

  [Fact]
  public async Task ResolveDeviceIds_ExpandsGroupsAndTagsAndIgnoresOtherTenantDevices()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
      TargetFilterMatchMode = FilterMatchMode.Any,
      Targets =
      [
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Device, DeviceId = foreignDevice.Id },
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.DeviceGroup, DeviceGroupId = groupId },
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = tag.Id },
      ],
    };

    var resolver = new ScriptScheduleTargetResolver();
    var deviceIds = await resolver.ResolveDeviceIds(
      db, tenant.Id, schedule.Targets, FilterMatchMode.Any, TestContext.Current.CancellationToken);

    Assert.Equal(2, deviceIds.Count);
    Assert.Contains(groupDevice.Id, deviceIds);
    Assert.Contains(taggedDevice.Id, deviceIds);
    Assert.DoesNotContain(foreignDevice.Id, deviceIds);
  }

  [Fact]
  public async Task ResolveDeviceIds_WhenMatchModeIsAll_AddsPickedDevicesInsteadOfNarrowing()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Picked Device Tenant");
    var first = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var second = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    List<ScriptScheduleTarget> targets =
    [
      new() { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Device, DeviceId = first.Id },
      new() { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Device, DeviceId = second.Id },
    ];

    var resolver = new ScriptScheduleTargetResolver();
    var deviceIds = await resolver.ResolveDeviceIds(
      db, tenant.Id, targets, FilterMatchMode.All, TestContext.Current.CancellationToken);

    // A device cannot match another device's target, so intersecting picked devices would reach nothing.
    Assert.Equal(2, deviceIds.Count);
    Assert.Contains(first.Id, deviceIds);
    Assert.Contains(second.Id, deviceIds);
  }

  [Fact]
  public async Task ResolveSchedulesForDevice_WhenMatchModeIsAll_ExcludesADeviceMissingOneTarget()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Inverse Combine Tenant");
    var creator = await scope.ServiceProvider.CreateTestUser(tenant.Id, "inverse@test.local");
    var customer = new Customer { TenantId = tenant.Id, Name = "Acme" };
    var prodTag = new Tag { Id = Guid.NewGuid(), Name = "Prod", TenantId = tenant.Id };
    var nightlyTag = new Tag { Id = Guid.NewGuid(), Name = "Nightly", TenantId = tenant.Id };
    db.Customers.Add(customer);
    db.Tags.AddRange(prodTag, nightlyTag);

    var script = new ScriptDefinition { TenantId = tenant.Id, Name = "Run.ps1", Content = "Write-Host 'hi'", TimeoutSeconds = 30 };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var both = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var partial = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    await SetCustomer(db, both.Id, customer.Id);
    await SetCustomer(db, partial.Id, customer.Id);
    await SetTag(db, both.Id, prodTag, nightlyTag);
    await SetTag(db, partial.Id, prodTag);

    var schedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      CreatedById = creator.Id,
      ScriptId = script.Id,
      Name = "Narrowed",
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
      Targets =
      [
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Customer, CustomerId = customer.Id },
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = prodTag.Id },
        new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Tag, TagId = nightlyTag.Id },
      ],
    };
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var resolver = new ScriptScheduleTargetResolver();

    var forBoth = await resolver.ResolveSchedulesForDevice(
      db, tenant.Id, both.Id, TestContext.Current.CancellationToken);
    var forPartial = await resolver.ResolveSchedulesForDevice(
      db, tenant.Id, partial.Id, TestContext.Current.CancellationToken);

    Assert.Equal([schedule.Id], forBoth.Select(x => x.Id));
    Assert.Empty(forPartial);
  }

  [Fact]
  public async Task RunAsync_TagTarget_SkipsDeviceTheCreatorMayNotExecuteOn()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Tag Skip Tenant");
    var creator = await scope.ServiceProvider.CreateTestUser(tenant.Id, "creator@test.local", PermissionPresets.ScriptsManager);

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

    var script = new ScriptDefinition { TenantId = tenant.Id, Name = "Run.ps1", Content = "Write-Host 'hi'", TimeoutSeconds = 30 };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var schedule = new ScriptSchedule
    {
      TenantId = tenant.Id,
      CreatedById = creator.Id,
      ScriptId = script.Id,
      Name = "Tag schedule",
      RepeatInterval = ScriptRepeatInterval.Hourly,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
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
    var run = await runner.Run(schedule.Id, TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var results = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken);

    Assert.Equal(2, results.Count);
    var allowed = results.Single(x => x.DeviceId == allowedDevice.Id);
    var denied = results.Single(x => x.DeviceId == deniedDevice.Id);

    // The reachable device passes authorization and gets a waiting row even though it is offline. The
    // other is refused, so a tag never spends device access the creator does not hold.
    Assert.Equal(ScriptRunResultStatus.Created, allowed.Status);
    Assert.Equal(ScriptRunResultStatus.Unauthorized, denied.Status);
  }

  [Fact]
  public async Task RunAsync_WhenCreatorCannotUseTheTerminal_RecordsUnauthorizedResult()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (tenant, _, scriptId, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Unauthorized Tenant",
      "no-terminal@test.local",
      PermissionPresets.ScriptsManager);

    await SetDeviceOffline(db, deviceId);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.Unauthorized, result.Status);

    // The row is readable with schedule-read alone, so it carries a caller-safe message rather than
    // the evaluation's denial reason, which names permission sources and scopes.
    Assert.Equal(
      "The schedule's creator does not have permission to run commands on this device.",
      result.Reason);
  }

  [Fact]
  public async Task RunAsync_WhenDeviceIsOffline_RecordsAWaitingRowForThePull()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run!.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.Created, result.Status);
    Assert.Null(result.FinishedAt);

    // The run carries the text it fired with, which is what the pull serves after a later edit.
    Assert.Equal("Write-Host 'hi'", run.ScriptContent);
    Assert.Equal(30, run.TimeoutSeconds);

    // The name is the row's own copy, which is what keeps it readable after the device is unenrolled.
    var device = await db.Devices
      .AsNoTracking()
      .FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(device.Name, result.DeviceName);
  }

  [Fact]
  public async Task RunAsync_WhenNoTargetsResolve_RecordsARunWithNoDeviceRows()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (tenant, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Empty Tenant",
      "empty@test.local",
      PermissionPresets.TenantAdministrator);

    // An empty group or tag is a target row that exists and resolves to no devices; deleting the only device instead would make the shape provider-dependent, because the database cascades the target row away while the in-memory tracker keeps the orphan.
    var schedule = await db.ScriptSchedules
      .Include(x => x.Targets)
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    var emptyTag = new Tag { Id = Guid.NewGuid(), Name = "Empty Tag", TenantId = tenant.Id };
    db.Tags.Add(emptyTag);
    db.ScriptScheduleTargets.RemoveRange(schedule.Targets);
    schedule.Targets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      Kind = ScriptScheduleTargetKind.Tag,
      TagId = emptyTag.Id,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    Assert.Empty(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run!.Id)
      .ToListAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task RunAsync_WhenTheCreatorIsLockedOut_RecordsTheLockoutReason()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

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
    // The only CI run of the disable-orphan update's SQL, so it needs a relational provider.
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
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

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
  public async Task RunAsync_WhenTheDeviceIsUnenrolled_ResultKeepsItsAliasAndCustomerName()
  {
    // Production unenrolls with a bulk delete that never loads the results, so only the database's
    // ON DELETE SET NULL keeps the run history. The in-memory provider would null the key client-side
    // instead and leave that constraint untested.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (tenant, _, _, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Snapshot Tenant",
      "snapshot@test.local",
      PermissionPresets.TenantAdministrator,
      PermissionPresets.DeviceSuperUser);

    await SetDeviceOffline(db, deviceId);

    var customer = new Customer { TenantId = tenant.Id, Name = "Acme" };
    db.Customers.Add(customer);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var device = await db.Devices.FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    device.Alias = "Front desk";
    device.CustomerId = customer.Id;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    // Unenrolling hard-deletes the device row and leaves the result standing with a null foreign key.
    db.Devices.Remove(device);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run!.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Null(result.DeviceId);
    Assert.Equal("Front desk", result.Alias);
    Assert.Equal("Acme", result.CustomerName);
  }

  [Fact]
  public async Task RunAsync_WhenTheNextWindowIsAlreadyPast_DoesNotCutTheRunOff()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, scriptId, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Stale Window Tenant",
      "stale@test.local",
      PermissionPresets.TenantAdministrator,
      PermissionPresets.DeviceSuperUser);

    var now = testApp.TimeProvider.GetUtcNow();
    var script = await db.ScriptDefinitions.FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    script.TimeoutSeconds = 3600;

    // This is the state a blocked schedule is left in. Its window is behind the clock.
    var schedule = await db.ScriptSchedules.FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    schedule.NextRunAt = now.AddMinutes(-10);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    var row = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == run!.Id && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    // A window behind the clock leaves nothing to run inside, so it must not become the cutoff. The agent
    // reads the duration derived from it, and a past cutoff means it reports the script as never worth
    // running rather than running it.
    Assert.True(row.Deadline > now);
    Assert.Equal(ScriptRunResultStatus.Dispatched, row.Status);
  }

  [Fact]
  public async Task RunAsync_WhenTheNextWindowIsSoonerThanTheTimeout_BoundsTheDeadlineByIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, scriptId, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Cutoff Tenant",
      "cutoff@test.local",
      PermissionPresets.TenantAdministrator,
      PermissionPresets.DeviceSuperUser);

    var now = testApp.TimeProvider.GetUtcNow();
    var script = await db.ScriptDefinitions.FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    script.TimeoutSeconds = 3600;

    var schedule = await db.ScriptSchedules.FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    schedule.NextRunAt = now.AddMinutes(1);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    var row = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == run!.Id && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    // The author allowed an hour but the next window is a minute away, so the dispatch is cut off at the
    // window rather than left to overlap the next run.
    Assert.True(row.Deadline < now.AddSeconds(script.TimeoutSeconds));

    // The push completed, so the row records that the server dispatched it.
    Assert.Equal(ScriptRunResultStatus.Dispatched, row.Status);
  }

  [Fact]
  public async Task RunAsync_WhenTheScheduleHasNoTargetRows_DisablesTheSchedule()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "No Target Rows Tenant",
      "no-target-rows@test.local",
      PermissionPresets.TenantAdministrator);

    // Deleting a device, group, tag, or customer cascades its target row, so an enabled schedule can
    // end up with nothing to run against.
    var targets = await db.ScriptScheduleTargets.ToListAsync(TestContext.Current.CancellationToken);
    db.ScriptScheduleTargets.RemoveRange(targets);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    // A run with zero results reads as a failed run every interval, so the schedule stops instead.
    Assert.Null(run);
    Assert.Empty(await db.ScriptRuns
      .IgnoreQueryFilters()
      .ToListAsync(TestContext.Current.CancellationToken));

    var schedule = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.False(schedule.IsEnabled);
    Assert.Null(schedule.NextRunAt);

    var entry = await db.AuditLogs
      .AsNoTracking()
      .SingleAsync(
        x => x.TargetId == scheduleId && x.ActionType == AuditLogActions.ScriptScheduleAutoDisabled,
        TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogActorTypes.System, entry.ActorPrincipalType);
    Assert.Null(entry.ActorPrincipalId);
    Assert.Equal(schedule.TenantId, entry.OwningTenantId);
  }

  [Fact]
  public async Task RunAsync_WhenTheScriptIsInAnotherTenant_RecordsAFailedRowWithoutText()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Missing Script Tenant",
      "missing-script@test.local",
      PermissionPresets.TenantAdministrator,
      PermissionPresets.DeviceSuperUser);

    // A schedule may only reference a script that exists, and a script from another tenant satisfies
    // the foreign key while the runner's tenant-scoped load finds nothing - the Postgres-legal way to
    // reach the missing-script branch.
    var otherTenant = await scope.ServiceProvider.CreateTestTenant("Missing Script Other Tenant");
    var foreignScript = new ScriptDefinition
    {
      TenantId = otherTenant.Id,
      Name = "Foreign.ps1",
      Content = "Write-Host 'foreign'",
      TimeoutSeconds = 30,
    };
    db.ScriptDefinitions.Add(foreignScript);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var schedule = await db.ScriptSchedules.FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    schedule.ScriptId = foreignScript.Id;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var result = Assert.Single(await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken));

    Assert.Equal(ScriptRunResultStatus.Failed, result.Status);

    // No waiting row may belong to a run without text, because the pull skips those runs.
    Assert.Null(run.ScriptContent);
    Assert.Null(run.TimeoutSeconds);
  }

  [Fact]
  public async Task RunAsync_WhenTheScriptLinkIsGone_DisablesTheScheduleWithoutRecordingARun()
  {
    // A user delete nulls the link without going through the script delete endpoint, so the runner
    // is the backstop that stops the schedule.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Scriptless Tenant",
      "scriptless@test.local",
      PermissionPresets.TenantAdministrator);

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.ScriptId = null;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.Null(run);
    Assert.False(await db.ScriptRuns.AnyAsync(
      x => x.ScheduleId == scheduleId,
      TestContext.Current.CancellationToken));

    var stopped = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.False(stopped.IsEnabled);
    Assert.Null(stopped.NextRunAt);
  }

  [Fact]
  public async Task Run_WhenADeviceHasAPriorWaitingRow_StillRecordsBothDevices()
  {
    // Relational so the Dispatched bookkeeping's ExecuteUpdateAsync SQL is exercised.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (tenant, creator, scriptId, scheduleId, busyDeviceId) = await CreateScheduleAsync(
      scope,
      "Busy Device Tenant",
      "busy@test.local",
      PermissionPresets.TenantAdministrator);

    var freeDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    db.ScriptScheduleTargets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = freeDevice.Id,
    });

    var now = testApp.TimeProvider.GetUtcNow();
    var previous = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = now.AddHours(-1),
    };
    db.ScriptRuns.Add(previous);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = previous,
      DeviceId = busyDeviceId,
      StartedAt = now.AddHours(-1),
      Status = ScriptRunResultStatus.Created,
      Deadline = now.AddHours(1),
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await SeedDeviceGrant(scope, creator.Id, tenant.Id, busyDeviceId, PermissionNames.DeviceScriptExecute);
    await SeedDeviceGrant(scope, creator.Id, tenant.Id, freeDevice.Id, PermissionNames.DeviceScriptExecute);

    var runner = scope.ServiceProvider.GetRequiredService<IScriptScheduleRunner>();
    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);

    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken);

    // The server does not infer whether a device is still running a prior window. Overlap is the agent's
    // concern. Both authorized devices get a row.
    Assert.Equal(2, rows.Count);
    Assert.All(rows, r => Assert.Equal(ScriptRunResultStatus.Dispatched, r.Status));
    Assert.All(rows, r => Assert.Null(r.FinishedAt));
    Assert.Equal(scriptId, run.ScriptId);
  }

  [Fact]
  public async Task Run_WhenThePushFails_LeavesTheRowWaiting()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var (_, _, _, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Lost Push Tenant",
      "lost-push@test.local",
      PermissionPresets.TenantAdministrator,
      PermissionPresets.DeviceSuperUser);

    var agentClient = new Mock<IAgentHubClient>();
    agentClient
      .Setup(client => client.DispatchScript(It.IsAny<ScriptDispatchRequestDto>()))
      .ThrowsAsync(new InvalidOperationException("no route to the agent"));
    var hubClients = new Mock<IHubClients<IAgentHubClient>>();
    hubClients
      .Setup(clients => clients.Clients(It.IsAny<string[]>()))
      .Returns(agentClient.Object);
    var agentHub = new Mock<IHubContext<AgentHub, IAgentHubClient>>();
    agentHub.SetupGet(context => context.Clients).Returns(hubClients.Object);

    var runner = new ScriptScheduleRunner(
      scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>(),
      scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      agentHub.Object,
      testApp.TimeProvider,
      scope.ServiceProvider.GetRequiredService<IAuditLogFactory>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptScheduleRunner>>());

    var run = await runner.Run(scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(run);
    var row = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == run!.Id && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    // A failed push is best-effort. The row stays waiting for the agent's pull, with no delivery status.
    Assert.Equal(ScriptRunResultStatus.Created, row.Status);
    Assert.Null(row.Reason);
    Assert.Null(row.FinishedAt);
  }

  [Fact]
  public async Task Sweep_ClaimsAnEnabledScheduleWhoseScriptLinkIsGone()
  {
    // A user delete nulls the link without disabling, so the due scan must still claim the schedule
    // for the runner's guard to turn it off on the next tick.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (_, _, _, scheduleId, _) = await CreateScheduleAsync(
      scope,
      "Scriptless Sweep Tenant",
      "scriptless-sweep@test.local",
      PermissionPresets.TenantAdministrator);

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.ScriptId = null;
    schedule.NextRunAt = testApp.TimeProvider.GetUtcNow().AddDays(1);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var runner = new RecordingScheduleRunner();
    await CreateService(dbFactory, runner, testApp).Sweep(TestContext.Current.CancellationToken);

    Assert.Contains(scheduleId, runner.Calls);
  }

  [Fact]
  public async Task Sweep_ExpiresOnlyRowsPastTheirDeadline()
  {
    // The only CI run of the overdue-expire update's SQL, so it needs a relational provider.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (tenant, _, _, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Deadline Tenant",
      "deadline@test.local",
      PermissionPresets.TenantAdministrator);

    var otherDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var thirdDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var now = testApp.TimeProvider.GetUtcNow();
    var run = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = now.AddHours(-2),
    };

    db.ScriptRuns.Add(run);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = deviceId,
      StartedAt = now.AddHours(-2),
      Status = ScriptRunResultStatus.Created,
      Deadline = now.AddMinutes(-1),
    });
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = thirdDevice.Id,
      StartedAt = now.AddHours(-2),
      Status = ScriptRunResultStatus.Dispatched,
      Deadline = now.AddMinutes(-1),
    });
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = otherDevice.Id,
      StartedAt = now.AddHours(-2),
      Status = ScriptRunResultStatus.Dispatched,
      Deadline = now.AddHours(1),
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await CreateService(dbFactory, new RecordingScheduleRunner(), testApp)
      .Sweep(TestContext.Current.CancellationToken);

    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.RunId == run.Id)
      .ToListAsync(TestContext.Current.CancellationToken);

    // A row still Created and one already Dispatched both end as TimedOut at the deadline, with one reason.
    Assert.Equal(ScriptRunResultStatus.TimedOut, rows.Single(x => x.DeviceId == deviceId).Status);
    Assert.Equal(ScriptRunResultStatus.TimedOut, rows.Single(x => x.DeviceId == thirdDevice.Id).Status);

    foreach (var id in new[] { deviceId, thirdDevice.Id })
    {
      var expired = rows.Single(x => x.DeviceId == id);
      Assert.NotNull(expired.FinishedAt);
      Assert.Equal("The device did not report a result before the deadline.", expired.Reason);
    }

    var stillWaiting = rows.Single(x => x.DeviceId == otherDevice.Id);
    Assert.Equal(ScriptRunResultStatus.Dispatched, stillWaiting.Status);
    Assert.Null(stillWaiting.FinishedAt);
    Assert.Null(stillWaiting.Reason);
  }

  [Fact]
  public async Task Sweep_RunsClaimedSchedulesConcurrently()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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
  public async Task Sweep_WhenADeviceIsStillWaitingOnAResult_StillClaimsTheWindow()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (tenant, _, _, scheduleId, deviceId) = await CreateScheduleAsync(
      scope,
      "Overlap Tenant",
      "overlap@test.local",
      PermissionPresets.TenantAdministrator);

    // Postgres keeps microseconds, so the fixture is truncated to what round-trips exactly.
    var now = testApp.TimeProvider.GetUtcNow();
    now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.NextRunAt = now;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var run = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = now.AddMinutes(-1),
    };
    var row = new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = deviceId,
      StartedAt = now.AddMinutes(-1),
      Status = ScriptRunResultStatus.Created,
      Deadline = now.AddHours(1),
    };
    db.ScriptRuns.Add(run);
    db.ScriptRunResults.Add(row);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // One device working on the previous window no longer holds the window back from the others.
    var runner = new RecordingScheduleRunner();
    await CreateService(dbFactory, runner, testApp).Sweep(TestContext.Current.CancellationToken);

    Assert.Equal([scheduleId], runner.Calls);

    var claimed = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    Assert.True(claimed.NextRunAt > now);
  }

  [Fact]
  public async Task Sweep_WhenAScheduleHasAnUnusableTimeZone_StillDispatchesTheOtherDueSchedules()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();

    var (unusableId, validId, dueAt) = await CreateDueSchedulesWithOneUnusableZone(scope, testApp);

    var runner = new RecordingScheduleRunner();
    await CreateService(dbFactory, runner, testApp).Sweep(TestContext.Current.CancellationToken);

    // The candidate read sorts by the window, so the unusable row is reached before this schedule.
    Assert.Equal([validId], runner.Calls);

    var skipped = await db.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .FirstAsync(x => x.Id == unusableId, TestContext.Current.CancellationToken);

    // Skipping is neither a claim nor a disable, so the row keeps the window and the switch its author set.
    Assert.True(skipped.IsEnabled);
    Assert.Equal(dueAt.AddHours(-1), skipped.NextRunAt!.Value);
  }

  [Fact]
  public async Task Sweep_WhenScheduleIsDisabledAndNothingRequested_SkipsIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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

    // The window is counted from the anchor, so a slow claim moves the instant and not the minute.
    Assert.All(claimed, s =>
    {
      Assert.Equal(17, s.NextRunAt!.Value.Minute);
      Assert.Equal(0, s.NextRunAt.Value.Second);
      Assert.InRange(s.NextRunAt.Value, s.LastRunAt!.Value.AddTicks(1), s.LastRunAt.Value.AddHours(1));
    });
  }

  [Fact]
  public async Task Sweep_WhenTheRunnerThrows_LeavesTheWindowConsumed()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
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

    // Advancing the window is the claim, so a dispatch that throws consumes it. The next window runs
    // normally rather than the failed one being retried on every tick.
    var after = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.True(after.NextRunAt > dueAt);
    Assert.False(after.RunOnDemand);
  }

  [Fact]
  public async Task Sweep_WhenTwoInstancesRaceForOneSchedule_RunsItOnce()
  {
    // The in-memory claim fallback is load-mutate-save, so it cannot fail to be atomic. Only a real
    // database can lose this race.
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

    Assert.NotNull(claimed.LastRunAt);
    Assert.True(claimed.NextRunAt > testApp.TimeProvider.GetUtcNow());
  }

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
      new PrincipalDescriptor(PrincipalType.User, userId, tenantId)));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }

  private static async Task SetCustomer(AppDb db, Guid deviceId, Guid customerId)
  {
    await db.Devices
      .Where(x => x.Id == deviceId)
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters.SetProperty(x => x.CustomerId, customerId),
          TestContext.Current.CancellationToken),
        entity => entity.CustomerId = customerId,
        TestContext.Current.CancellationToken);
  }

  private static async Task SetDeviceOffline(AppDb db, Guid deviceId)
  {
    await db.Devices
      .Where(x => x.Id == deviceId)
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.IsOnline, false)
            .SetProperty(x => x.ConnectionId, string.Empty),
          TestContext.Current.CancellationToken),
        entity =>
        {
          entity.IsOnline = false;
          entity.ConnectionId = string.Empty;
        },
        TestContext.Current.CancellationToken);
  }

  private static async Task SetTag(AppDb db, Guid deviceId, params Tag[] tags)
  {
    var device = await db.Devices.FirstAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
    device.Tags = [.. tags];
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }

  /// <summary>
  /// Seeds one schedule whose zone cannot be resolved, sorted ahead of a valid schedule due in the same
  /// tick.
  /// </summary>
  private async Task<(Guid UnusableScheduleId, Guid ValidId, DateTimeOffset DueAt)> CreateDueSchedulesWithOneUnusableZone(
    IServiceScope scope,
    TestApp testApp)
  {
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var (_, _, _, unusableId, _) = await CreateScheduleAsync(
      scope,
      "Unusable Zone Tenant",
      "unusable-zone@test.local",
      PermissionPresets.TenantAdministrator);
    var (_, _, _, validId, _) = await CreateScheduleAsync(
      scope,
      "Valid Zone Tenant",
      "valid-zone@test.local",
      PermissionPresets.TenantAdministrator);

    // Postgres keeps microseconds, so the fixture is truncated to what round-trips exactly.
    var dueAt = testApp.TimeProvider.GetUtcNow();
    dueAt = dueAt.AddTicks(-(dueAt.Ticks % TimeSpan.TicksPerMicrosecond));

    var unusable = await db.ScriptSchedules.FirstAsync(
      x => x.Id == unusableId,
      TestContext.Current.CancellationToken);
    unusable.TimeZoneId = UnusableTimeZoneId;
    unusable.NextRunAt = dueAt.AddHours(-1);
    unusable.RunOnDemand = true;

    var valid = await db.ScriptSchedules.FirstAsync(
      x => x.Id == validId,
      TestContext.Current.CancellationToken);
    valid.NextRunAt = dueAt;

    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return (unusableId, validId, dueAt);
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
      TimeoutSeconds = 30,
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
      RepeatInterval = ScriptRepeatInterval.Hourly,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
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

    public async Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken)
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
  /// Stands in for execution so a sweep test observes which schedules were dispatched rather than what
  /// a device did.
  /// </summary>
  private sealed class RecordingScheduleRunner : IScriptScheduleRunner
  {
    public List<Guid> Calls { get; } = [];

    public Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken)
    {
      Calls.Add(scheduleId);
      return Task.FromResult<ScriptRun?>(null);
    }
  }

  /// <summary>
  /// Fails every run so a sweep test observes what happens to the window when the runner throws.
  /// </summary>
  private sealed class ThrowingScheduleRunner : IScriptScheduleRunner
  {
    public Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken) =>
      throw new InvalidOperationException("The runner failed.");
  }
}
