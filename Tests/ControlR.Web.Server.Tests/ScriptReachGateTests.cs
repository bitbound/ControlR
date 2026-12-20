using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Authorization.Capabilities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Which device changes the script reach gate bars: only those a schedule would start reaching, and
/// none while scripting is off.
/// </summary>
public class ScriptReachGateTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutputHelper = testOutput;

  [Fact]
  public async Task RequireReachForExposure_WhenAScheduleAlreadyReachedTheDevice_ReturnsOk()
  {
    // Postgres, so the schedule and device queries are translated and the target rows meet their keys.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper, useInMemoryDatabase: false);
    using var scope = testApp.App.Services.CreateScope();
    var (tenantId, actor, deviceId) = await CreateActorWithDevice(testApp.Services);
    var group = await CreateDeviceGroup(testApp.Services, tenantId);

    // The schedule matches either target and the device already carries the tag, so the group adds nothing.
    var tagId = await CreateTag(scope.ServiceProvider, tenantId, deviceId);
    await testApp.Services.CreateScheduleTargeting(
      tenantId,
      actor.PrincipalId,
      FilterMatchMode.Any,
      (ScriptScheduleTargetKind.DeviceGroup, group.Id),
      (ScriptScheduleTargetKind.Tag, tagId));

    var result = await scope.ServiceProvider.GetRequiredService<IScriptReachGate>().RequireReachForExposure(
      actor,
      tenantId,
      new ScriptReachExposure(ScriptScheduleTargetKind.DeviceGroup, group.Id),
      [deviceId],
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task RequireReachForExposure_WhenAScheduleWouldReachTheDeviceAndTheActorCanRunScriptsOnIt_ReturnsOk()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var (tenantId, actor, deviceId) = await CreateActorWithDevice(testApp.Services);
    await testApp.Services.GrantTenantPermissions(
      tenantId, actor.PrincipalId, PermissionNames.DeviceScriptExecute);

    var group = await CreateDeviceGroup(testApp.Services, tenantId);
    await testApp.Services.CreateScheduleTargeting(
      tenantId, actor.PrincipalId, FilterMatchMode.All, (ScriptScheduleTargetKind.DeviceGroup, group.Id));

    var result = await scope.ServiceProvider.GetRequiredService<IScriptReachGate>().RequireReachForExposure(
      actor,
      tenantId,
      new ScriptReachExposure(ScriptScheduleTargetKind.DeviceGroup, group.Id),
      [deviceId],
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task RequireReachForExposure_WhenNoScheduleTargetsTheAddedGroup_ReturnsOk()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var (tenantId, actor, deviceId) = await CreateActorWithDevice(testApp.Services);

    var result = await scope.ServiceProvider.GetRequiredService<IScriptReachGate>().RequireReachForExposure(
      actor,
      tenantId,
      new ScriptReachExposure(ScriptScheduleTargetKind.DeviceGroup, Guid.NewGuid()),
      [deviceId],
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task RequireReachForExposure_WhenTheScheduleWouldStillNotReachTheDevice_ReturnsOk()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutputHelper);
    using var scope = testApp.App.Services.CreateScope();
    var (tenantId, actor, deviceId) = await CreateActorWithDevice(testApp.Services);
    var group = await CreateDeviceGroup(testApp.Services, tenantId);
    var tagId = await CreateTag(scope.ServiceProvider, tenantId);

    // The schedule needs the tag as well as the group, and the device does not carry the tag.
    await testApp.Services.CreateScheduleTargeting(
      tenantId,
      actor.PrincipalId,
      FilterMatchMode.All,
      (ScriptScheduleTargetKind.DeviceGroup, group.Id),
      (ScriptScheduleTargetKind.Tag, tagId));

    var result = await scope.ServiceProvider.GetRequiredService<IScriptReachGate>().RequireReachForExposure(
      actor,
      tenantId,
      new ScriptReachExposure(ScriptScheduleTargetKind.DeviceGroup, group.Id),
      [deviceId],
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task RequireReach_WhenScriptingIsDisabled_ReturnsOk()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(
      _testOutputHelper,
      new Dictionary<string, string?> { ["ExperimentalFeatures:EnableScripting"] = "false" });
    using var scope = testApp.App.Services.CreateScope();
    var (tenantId, actor, deviceId) = await CreateActorWithDevice(testApp.Services);
    var group = await CreateDeviceGroup(testApp.Services, tenantId);
    await testApp.Services.CreateScheduleTargeting(
      tenantId, actor.PrincipalId, FilterMatchMode.All, (ScriptScheduleTargetKind.DeviceGroup, group.Id));

    var gate = scope.ServiceProvider.GetRequiredService<IScriptReachGate>();
    var reach = await gate.RequireReach(actor, tenantId, [deviceId], TestContext.Current.CancellationToken);
    var exposure = await gate.RequireReachForExposure(
      actor,
      tenantId,
      new ScriptReachExposure(ScriptScheduleTargetKind.DeviceGroup, group.Id),
      [deviceId],
      TestContext.Current.CancellationToken);

    Assert.True(reach.IsSuccess);
    Assert.True(exposure.IsSuccess);
  }

  private static async Task<(Guid TenantId, PrincipalDescriptor Actor, Guid DeviceId)> CreateActorWithDevice(
    IServiceProvider services)
  {
    var tenant = await services.CreateTestTenant();
    var user = await services.CreateTestUser(tenant.Id, $"reach-{Guid.NewGuid():N}@t.local");
    var device = await services.CreateTestDevice(tenant.Id);
    return (tenant.Id, new PrincipalDescriptor(PrincipalType.User, user.Id, tenant.Id), device.Id);
  }

  private static async Task<DeviceGroup> CreateDeviceGroup(IServiceProvider services, Guid tenantId)
  {
    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var group = new DeviceGroup { Name = $"group-{Guid.NewGuid():N}", TenantId = tenantId, Members = [] };
    db.DeviceGroups.Add(group);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    return group;
  }

  private static async Task<Guid> CreateTag(IServiceProvider services, Guid tenantId, Guid? deviceId = null)
  {
    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var tag = new Tag { Name = $"tag-{Guid.NewGuid():N}", TenantId = tenantId, Type = TagType.Permission };
    db.Tags.Add(tag);

    if (deviceId is { } id)
    {
      var device = await db.Devices
        .Include(x => x.Tags)
        .FirstAsync(x => x.Id == id, TestContext.Current.CancellationToken);
      device.Tags ??= [];
      device.Tags.Add(tag);
    }

    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    return tag.Id;
  }
}
