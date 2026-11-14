using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The handler-side boundaries of the schedule API: the script a schedule points at has to belong to
/// the caller's tenant, the list has to stay inside the tenant, editing a schedule replaces rather
/// than accumulates its targets, and a run-now request asks for a run instead of performing one on
/// the request thread.
/// </summary>
public class ScriptSchedulesV1ControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CreateSchedule_WhenScriptBelongsToAnotherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Owner Tenant",
      "schedule-owner@test.local",
      PermissionPresets.TenantAdministrator);

    var otherTenant = await scope.ServiceProvider.CreateTestTenant("Other Tenant");
    var otherScriptId = await CreateScriptAsync(db, otherTenant.Id, "Other.ps1");

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        otherScriptId,
        60,
        120,
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, Guid.NewGuid(), null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task GetAllSchedules_ReturnsOnlyTheCallingTenantsSchedules()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controllerA, tenantA, userA) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Tenant A",
      "owner-a@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptAId = await CreateScriptAsync(db, tenantA.Id, "Alpha.ps1");
    await CreateScheduleAsync(db, tenantA.Id, userA.Id, scriptAId, "Alpha schedule");

    var serverController = await scope.CreateControllerWithServerPrincipal<ScriptSchedulesController>();
    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");
    var scriptBId = await CreateScriptAsync(db, tenantB.Id, "Beta.ps1");
    await CreateScheduleAsync(db, tenantB.Id, userA.Id, scriptBId, "Beta schedule");

    var result = await controllerA.GetAll(db, tenantA.Id, TestContext.Current.CancellationToken);
    var response = Assert.IsType<ScriptSchedulesResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    Assert.Single(response.Items);
    Assert.Equal("Alpha schedule", response.Items[0].Name);
  }

  [Fact]
  public async Task UpdateSchedule_ReplacesTheTargetList()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Targets Tenant",
      "targets@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Rotating targets");

    var firstDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var secondDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Rotating targets",
        scriptId,
        60,
        120,
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, secondDevice.Id, null, null)]),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var schedule = await db.ScriptSchedules
      .Include(x => x.Targets)
      .FirstOrDefaultAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);

    Assert.NotNull(schedule);
    var target = Assert.Single(schedule.Targets);
    Assert.Equal(secondDevice.Id, target.DeviceId);
    Assert.NotEqual(firstDevice.Id, target.DeviceId);
  }

  [Fact]
  public async Task RunNow_SetsRunOnDemandInsteadOfDispatching()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Run Now Tenant",
      "run-now@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Now.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Run me");

    var result = await controller.RunNow(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);

    Assert.IsType<AcceptedAtActionResult>(result.Result);

    var schedule = await db.ScriptSchedules.FirstOrDefaultAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);

    Assert.NotNull(schedule);
    Assert.True(schedule.RunOnDemand);

    // Nothing ran on the request thread, so no run exists yet. Whichever instance claims the schedule
    // produces it.
    Assert.False(await db.ScriptRuns.AnyAsync(
      x => x.ScheduleId == scheduleId,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateSchedule_WhenTargetDeviceBelongsToAnotherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Target Tenant",
      "target-owner@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Local.ps1");

    var otherTenant = await scope.ServiceProvider.CreateTestTenant("Other Target Tenant");
    var foreignDevice = await scope.ServiceProvider.CreateTestDevice(otherTenant.Id);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        scriptId,
        60,
        120,
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, foreignDevice.Id, null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task UpdateSchedule_WhenTargetGroupDoesNotExist_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Missing Group Tenant",
      "missing-group@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Group targets");

    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Group targets",
        scriptId,
        60,
        120,
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.DeviceGroup, null, Guid.NewGuid(), null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
  }

  [Fact]
  public async Task WriteEndpoints_WhenCallerIsNotTheCreator_ReturnForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Ownership Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Owned.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Owned schedule");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    // A second writer in the same tenant. A run executes as the creator, so letting this caller
    // repoint or trigger the schedule would spend the creator's device access, not their own.
    var otherUser = await scope.ServiceProvider.CreateTestUser(tenant.Id, "other@test.local", PermissionPresets.TenantAdministrator);
    var otherController = await scope.CreateControllerWithUser<ScriptSchedulesController>(otherUser);

    var updateResult = await otherController.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Repointed",
        scriptId,
        60,
        120,
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);
    Assert.IsType<ForbidResult>(updateResult.Result);

    var runResult = await otherController.RunNow(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<ForbidResult>(runResult.Result);

    var deleteResult = await otherController.Delete(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<ForbidResult>(deleteResult);

    var schedule = await db.ScriptSchedules
      .AsNoTracking()
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    Assert.Equal("Owned schedule", schedule.Name);
  }

  [Fact]
  public async Task RunNow_ReturnsTheSchedulesTargets()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Run Targets Tenant",
      "run-targets@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Now.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "With targets");

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    db.ScriptScheduleTargets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // A fresh context, like a real request gets. The seeding context still tracks the target row and
    // would fix it onto the schedule's navigation even if the query never loaded it.
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();
    await using var requestDb = await dbFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);

    var result = await controller.RunNow(requestDb, scheduleId, tenant.Id, TestContext.Current.CancellationToken);

    var accepted = Assert.IsType<AcceptedAtActionResult>(result.Result);
    var dto = Assert.IsType<ScriptScheduleDto>(accepted.Value);
    var target = Assert.Single(dto.Targets);
    Assert.Equal(device.Id, target.DeviceId);
  }

  private static async Task<Guid> CreateScheduleAsync(
    AppDb db,
    Guid tenantId,
    Guid createdById,
    Guid scriptId,
    string name)
  {
    var schedule = new ScriptSchedule
    {
      TenantId = tenantId,
      CreatedById = createdById,
      ScriptId = scriptId,
      Name = name,
      IntervalMinutes = 60,
      TimeoutSeconds = 120,
      IsEnabled = true,
    };

    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    return schedule.Id;
  }

  private static async Task<Guid> CreateScriptAsync(
    AppDb db,
    Guid tenantId,
    string name)
  {
    var script = new ScriptDefinition
    {
      TenantId = tenantId,
      Name = name,
      Content = "Write-Host 'hi'",
    };

    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    return script.Id;
  }
}
