using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The handler-side boundaries of the schedule API: the script a schedule points at has to belong to
/// the caller's tenant, the list has to stay inside the tenant, editing a schedule replaces rather
/// than accumulates its targets, and a run-now request asks for a run instead of performing one on
/// the request thread.
/// </summary>
public class ScriptSchedulesV1ControllerTests(ITestOutputHelper testOutput)
{
  private static readonly DateTime _anchor = new(2026, 1, 1, 0, 17, 0);

  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CreateAndUpdate_CarryWeekDaysIntoTheRowAndReStampTheWindow()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Week Days Tenant",
      "week-days@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Weekdays.ps1");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    IReadOnlyList<ScriptScheduleTargetDto> targets =
      [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)];

    var created = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Weekdays", scriptId, ScriptRepeatInterval.Weekly, _anchor, "UTC", true, targets,
        WeekDays: ScriptWeekDays.Monday | ScriptWeekDays.Wednesday),
      TestContext.Current.CancellationToken);

    var createdDto = Assert.IsType<ScriptScheduleDto>(Assert.IsType<CreatedAtActionResult>(created.Result).Value);
    Assert.Equal(ScriptWeekDays.Monday | ScriptWeekDays.Wednesday, createdDto.WeekDays);
    Assert.Contains(createdDto.NextRunAt!.Value.DayOfWeek, new[] { DayOfWeek.Monday, DayOfWeek.Wednesday });

    var updated = await controller.Update(
      db,
      createdDto.Id,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Weekdays", scriptId, ScriptRepeatInterval.Weekly, _anchor, "UTC", true, targets,
        WeekDays: ScriptWeekDays.Tuesday | ScriptWeekDays.Thursday),
      TestContext.Current.CancellationToken);

    var updatedDto = Assert.IsType<ScriptScheduleDto>(Assert.IsType<OkObjectResult>(updated.Result).Value);
    Assert.Contains(updatedDto.NextRunAt!.Value.DayOfWeek, new[] { DayOfWeek.Tuesday, DayOfWeek.Thursday });

    var stored = await db.ScriptSchedules.AsNoTracking().FirstAsync(
      x => x.Id == createdDto.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(ScriptWeekDays.Tuesday | ScriptWeekDays.Thursday, stored.WeekDays);
  }

  [Fact]
  public async Task CreateSchedule_RecordsTheNewScheduleInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Create History Tenant",
      "create-history@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");

    var created = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Daily, _anchor, "UTC", false, []),
      TestContext.Current.CancellationToken);

    var dto = Assert.IsType<ScriptScheduleDto>(Assert.IsType<CreatedAtActionResult>(created.Result).Value);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == dto.Id && x.ActionType == AuditLogActions.ScriptScheduleCreated,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptSchedule, entry.TargetType);
    Assert.Equal(tenant.Id, entry.OwningTenantId);
    Assert.Equal(user.Id, entry.ActorPrincipalId);
    Assert.Contains("Nightly", entry.AfterJson);
    Assert.Null(entry.BeforeJson);
  }

  [Fact]
  public async Task CreateSchedule_WhenATargetDeviceIsOutOfReach_ReturnsForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Create Reach Tenant",
      "create-reach@test.local",
      PermissionPresets.ScriptsManager);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateSchedule_WhenEnabledWithNoTargets_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Enabled Draft Tenant",
      "enabled-draft@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Daily, _anchor, "UTC", true, []),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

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

    // A real device in the caller's tenant lets target validation pass, so the 404 isolates the
    // script's tenant check. A nonexistent device would 404 even without that check.
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        otherScriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);

    // Pin the 404 to the script check rather than target validation. The title is normalized
    // app-wide, so the detail is what names the source.
    var details = Assert.IsType<ProblemDetails>(problem.Value);
    Assert.Equal($"Script {otherScriptId} was not found for this tenant.", details.Detail);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateSchedule_WhenScriptIsAnotherUsersPersonal_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Personal Script Schedule Tenant",
      "scheduler@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptSchedulesWrite);
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsRead);

    var owner = await scope.ServiceProvider.CreateTestUser(tenant.Id, "script-owner@test.local");
    var personalScript = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Private.ps1",
      Content = "Write-Host 'secret'",
      OwnerUserId = owner.Id,
    };
    db.ScriptDefinitions.Add(personalScript);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        personalScript.Id,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    // The caller may read the tenant library but not this personal script, so the schedule must
    // not bind it. Otherwise the caller could run it and read the captured output.
    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateSchedule_WhenStartAtCarriesAnOffset_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Offset Anchor Tenant",
      "offset-anchor@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        scriptId,
        ScriptRepeatInterval.Daily,
        DateTime.SpecifyKind(_anchor, DateTimeKind.Utc),
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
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
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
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
  public async Task CreateSchedule_WhenTheTimeZoneIsUnknown_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Bad Zone Tenant",
      "bad-zone@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly",
        scriptId,
        ScriptRepeatInterval.Daily,
        _anchor,
        "Mars/Olympus_Mons",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateSchedule_WhenWeekDaysNameNoRealDay_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Bad Week Days Tenant",
      "bad-week-days@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Weekly, _anchor, "UTC", true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)],
        WeekDays: (ScriptWeekDays)128),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateSchedule_WithNoTargets_CreatesADisabledDraft()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Draft Tenant",
      "draft@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Daily, _anchor, "UTC", false, []),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    var dto = Assert.IsType<ScriptScheduleDto>(created.Value);
    Assert.Empty(dto.Targets);
    Assert.False(dto.IsEnabled);
    Assert.Null(dto.NextRunAt);

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    IReadOnlyList<ScriptScheduleTargetDto> targets =
      [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)];

    var updated = await controller.Update(
      db,
      dto.Id,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Daily, _anchor, "UTC", true, targets),
      TestContext.Current.CancellationToken);

    var updatedDto = Assert.IsType<ScriptScheduleDto>(Assert.IsType<OkObjectResult>(updated.Result).Value);
    Assert.True(updatedDto.IsEnabled);
    Assert.NotNull(updatedDto.NextRunAt);
  }

  [Fact]
  public async Task DeleteSchedule_RecordsTheRemovedTargetsInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Delete History Tenant",
      "delete-history@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Nightly");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var updated = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Nightly",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(updated.Result);

    var result = await controller.Delete(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == scheduleId && x.ActionType == AuditLogActions.ScriptScheduleDeleted,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptSchedule, entry.TargetType);
    Assert.Equal(tenant.Id, entry.OwningTenantId);
    Assert.Contains(device.Id.ToString(), entry.BeforeJson);
    Assert.Null(entry.AfterJson);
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
  public async Task GetResultOutput_WhenTheCallerMayExecuteOnTheDevice_ReturnsTheCapturedOutput()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Output Allow Tenant",
      "output-allow@test.local",
      PermissionPresets.TenantAdministrator);

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, caller.Id, scriptId, "Output");
    var (runId, resultId) = await SeedResultAsync(db, tenant.Id, scheduleId, device.Id, "Allowed", "hello from the device");

    await SeedDeviceGrant(scope, caller.Id, tenant.Id, device.Id, PermissionNames.DeviceScriptExecute);

    var result = await controller.GetResultOutput(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scheduleId,
      runId,
      resultId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    var output = Assert.IsType<ScriptRunResultOutputDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    Assert.Equal("hello from the device", output.Stdout);
  }

  [Fact]
  public async Task GetResultOutput_WhenTheCallerMayNotExecuteOnTheDevice_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Output Deny Tenant",
      "output-deny@test.local",
      PermissionPresets.ScriptsManager);

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, caller.Id, scriptId, "Output");
    var (runId, resultId) = await SeedResultAsync(db, tenant.Id, scheduleId, device.Id, "Denied", "secret output");

    var result = await controller.GetResultOutput(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scheduleId,
      runId,
      resultId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result.Result);
  }

  [Fact]
  public async Task PreviewTargets_ReturnsOnlyTheCustomersDevicesWithTheirCustomerName()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Preview Tenant",
      "preview@test.local",
      PermissionPresets.TenantAdministrator);

    var customer = new Customer { TenantId = tenant.Id, Name = "Acme" };
    db.Customers.Add(customer);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var owned = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var unowned = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var ownedDevice = await db.Devices.FirstAsync(x => x.Id == owned.Id, TestContext.Current.CancellationToken);
    ownedDevice.CustomerId = customer.Id;
    ownedDevice.Alias = "Front desk";
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // Script execute is an experimental permission, so the admin preset does not carry it.
    await SeedDeviceGrant(scope, user.Id, tenant.Id, owned.Id, PermissionNames.DeviceScriptExecute);
    await SeedDeviceGrant(scope, user.Id, tenant.Id, unowned.Id, PermissionNames.DeviceScriptExecute);

    IReadOnlyList<ScriptScheduleTargetDto> targets =
      [new(ScriptScheduleTargetKind.Customer, null, null, null, customer.Id)];

    var resolver = scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>();
    var result = await controller.PreviewTargets(
      db,
      resolver,
      tenant.Id,
      new ScriptTargetPreviewRequestDto(targets),
      TestContext.Current.CancellationToken);

    var response = Assert.IsType<ScriptTargetPreviewResponseDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

    Assert.Equal(1, response.TotalDevices);
    Assert.Equal([owned.Id], response.Devices.Select(x => x.Id));
    Assert.Equal("Acme", response.Devices[0].CustomerName);
    Assert.Equal("Front desk", response.Devices[0].Alias);
    Assert.DoesNotContain(unowned.Id, response.Devices.Select(x => x.Id));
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

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    db.ScriptScheduleTargets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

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
  public async Task RunNow_WhenATargetDeviceIsOutOfReach_KeepsTheScheduleUnclaimed()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Run Reach Tenant",
      "run-reach@test.local",
      PermissionPresets.ScriptsManager);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Now.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Reach");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    db.ScriptScheduleTargets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>();
    await using var requestDb = await dbFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);

    var result = await controller.RunNow(requestDb, scheduleId, tenant.Id, TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);

    await using var verifyDb = await dbFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);
    Assert.False(await verifyDb.ScriptSchedules
      .Where(x => x.Id == scheduleId)
      .Select(x => x.RunOnDemand)
      .FirstAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task RunNow_WhenTheScheduleHasNoScript_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "No script Run Tenant",
      "no-script-run@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Now.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Scriptless");

    var schedule = await db.ScriptSchedules.FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    schedule.ScriptId = null;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.RunNow(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    var reloaded = await db.ScriptSchedules.AsNoTracking().FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    Assert.False(reloaded.RunOnDemand);
  }

  [Fact]
  public async Task RunNow_WhenTheScheduleHasNoTargets_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Empty Run Tenant",
      "empty-run@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Now.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "No targets");

    var result = await controller.RunNow(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    var schedule = await db.ScriptSchedules.AsNoTracking().FirstAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken);
    Assert.False(schedule.RunOnDemand);
  }

  [Fact]
  public async Task ScheduleEndpoints_WhenScheduleBelongsToAnotherTenant_ReturnNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenantA = await scope.ServiceProvider.CreateTestTenant("Tenant A");
    var scriptAId = await CreateScriptAsync(db, tenantA.Id, "Local.ps1");
    var deviceA = await scope.ServiceProvider.CreateTestDevice(tenantA.Id);

    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");
    var userB = await scope.ServiceProvider.CreateTestUser(tenantB.Id, "foreign-owner@test.local");
    var scriptBId = await CreateScriptAsync(db, tenantB.Id, "Foreign.ps1");
    var scheduleBId = await CreateScheduleAsync(db, tenantB.Id, userB.Id, scriptBId, "Foreign schedule");

    var runB = new ScriptRun
    {
      TenantId = tenantB.Id,
      ScheduleId = scheduleBId,
      StartedAt = DateTimeOffset.UtcNow,
    };
    db.ScriptRuns.Add(runB);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // A server principal resolves unfiltered, so only each handler's explicit tenant predicate keeps
    // Tenant A's request from reaching Tenant B's schedule by id.
    var controller = await scope.CreateControllerWithServerPrincipal<ScriptSchedulesController>();

    var get = await controller.Get(db, scheduleBId, tenantA.Id, TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(get.Result);

    var searchRuns = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleBId,
      tenantA.Id,
      new ScriptRunSearchRequestDto(),
      TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(searchRuns.Result);

    var searchResults = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleBId,
      runB.Id,
      tenantA.Id,
      new ScriptRunResultSearchRequestDto(),
      TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(searchResults.Result);

    // The script and device are Tenant A's, so Update clears its script and target checks and the
    // only remaining rejection is the schedule load's tenant predicate.
    var update = await controller.Update(
      db,
      scheduleBId,
      tenantA.Id,
      new ScriptScheduleUpdateRequestDto(
        "Repointed",
        scriptAId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, deviceA.Id, null, null)]),
      TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(update.Result);

    var runNow = await controller.RunNow(db, scheduleBId, tenantA.Id, TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(runNow.Result);

    var delete = await controller.Delete(db, scheduleBId, tenantA.Id, TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(delete);

    var stored = await db.ScriptSchedules.AsNoTracking().FirstAsync(
      x => x.Id == scheduleBId,
      TestContext.Current.CancellationToken);
    Assert.Equal("Foreign schedule", stored.Name);
    Assert.Equal(scriptBId, stored.ScriptId);
    Assert.False(stored.RunOnDemand);
  }

  // The run counters and the execute scope are query expressions, not in-memory work, so only a
  // relational run proves they translate. The in-memory provider would accept either shape.
  [Fact]
  public async Task SearchEndpoints_AgainstPostgres_TranslateTheProjectedCountsAndTheExecuteScope()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Postgres Search Tenant",
      "pg-search@test.local",
      PermissionPresets.TenantAdministrator);

    var reachable = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var unreachable = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, caller.Id, scriptId, "Postgres");

    var customer = new Customer { TenantId = tenant.Id, Name = "Postgres Customer" };
    db.Customers.Add(customer);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var reachableDevice = await db.Devices.FirstAsync(x => x.Id == reachable.Id, TestContext.Current.CancellationToken);
    reachableDevice.Alias = "zulu";
    reachableDevice.CustomerId = customer.Id;

    var unreachableDevice = await db.Devices.FirstAsync(x => x.Id == unreachable.Id, TestContext.Current.CancellationToken);
    unreachableDevice.Alias = "alpha";
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var (runId, _) = await SeedResultAsync(
      db,
      tenant.Id,
      scheduleId,
      reachable.Id,
      "Front desk",
      "output",
      alias: "zulu",
      customerName: "Postgres Customer");

    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      RunId = runId,
      Alias = "alpha",
      DeviceId = unreachable.Id,
      DeviceName = "Back office",
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Failed,
    });
    var emptyRun = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
    };
    db.ScriptRuns.Add(emptyRun);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await SeedDeviceGrant(scope, caller.Id, tenant.Id, reachable.Id, PermissionNames.DeviceScriptExecute);

    var runs = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        SortDefinitions =
        [
          new ColumnSort { PropertyName = nameof(ScriptRun.StartedAt), Descending = false, SortOrder = 0 }
        ],
      },
      TestContext.Current.CancellationToken);

    var runPage = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(runs.Result!).Value);
    Assert.Equal(2, runPage.TotalItems);
    Assert.Equal(ScriptRunStatus.Failed, runPage.Items[0].Status);
    Assert.Equal(0, runPage.Items[0].SucceededCount);
    Assert.Equal(ScriptRunStatus.PartiallyCompleted, runPage.Items[1].Status);
    Assert.Equal(1, runPage.Items[1].SucceededCount);

    var recent = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRun.StartedAt),
            Operator = FilterOperator.DateTime.After,
            Value = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"),
          }
        ],
      },
      TestContext.Current.CancellationToken);

    var recentPage = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(recent.Result!).Value);
    Assert.Equal(1, recentPage.TotalItems);
    Assert.Equal(runId, recentPage.Items[0].Id);

    // A counter sort and a counter filter each become a correlated aggregate in the statement.
    var byCount = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        SortDefinitions =
        [
          new ColumnSort { PropertyName = nameof(ScriptRunDto.SucceededCount), Descending = true, SortOrder = 0 }
        ],
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunDto.SucceededCount),
            Operator = FilterOperator.Number.GreaterThanOrEqual,
            Value = "1",
          }
        ],
      },
      TestContext.Current.CancellationToken);

    var byCountPage = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(byCount.Result!).Value);
    Assert.Equal(1, byCountPage.TotalItems);
    Assert.Equal(runId, byCountPage.Items[0].Id);

    var failed = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunStatus),
            Operator = FilterOperator.Enum.Is,
            Value = nameof(ScriptRunStatus.Failed),
          }
        ],
      },
      TestContext.Current.CancellationToken);

    var failedPage = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(failed.Result!).Value);
    Assert.Equal(1, failedPage.TotalItems);
    Assert.Equal(emptyRun.Id, failedPage.Items[0].Id);

    var sortedByStatus = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        SortDefinitions =
        [
          new ColumnSort { PropertyName = nameof(ScriptRunStatus), Descending = false, SortOrder = 0 }
        ],
      },
      TestContext.Current.CancellationToken);

    var statusPage = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(sortedByStatus.Result!).Value);
    Assert.Equal(ScriptRunStatus.Failed, statusPage.Items[0].Status);
    Assert.Equal(ScriptRunStatus.PartiallyCompleted, statusPage.Items[1].Status);

    var results = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      runId,
      tenant.Id,
      new ScriptRunResultSearchRequestDto { SearchText = "front" },
      TestContext.Current.CancellationToken);

    var resultPage = Assert.IsType<ScriptRunResultsResponseDto>(Assert.IsType<OkObjectResult>(results.Result!).Value);
    var row = Assert.Single(resultPage.Items);
    Assert.Equal("Front desk", row.DeviceName);
    Assert.Equal(1, resultPage.TotalItems);

    // Both rows now reach the caller, so the alias sort has two stored columns to order rather than a
    // join to the device.
    await SeedDeviceGrant(scope, caller.Id, tenant.Id, unreachable.Id, PermissionNames.DeviceScriptExecute);

    var byAlias = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      runId,
      tenant.Id,
      new ScriptRunResultSearchRequestDto
      {
        SortDefinitions =
        [
          new ColumnSort { PropertyName = nameof(ScriptRunResultDto.Alias), Descending = false, SortOrder = 0 }
        ],
      },
      TestContext.Current.CancellationToken);

    var aliasPage = Assert.IsType<ScriptRunResultsResponseDto>(Assert.IsType<OkObjectResult>(byAlias.Result!).Value);
    Assert.Equal(["alpha", "zulu"], aliasPage.Items.Select(x => x.Alias));

    var byCustomer = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      runId,
      tenant.Id,
      new ScriptRunResultSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunResultDto.CustomerName),
            Operator = FilterOperator.String.Contains,
            Value = "Postgres",
          }
        ],
      },
      TestContext.Current.CancellationToken);

    var customerPage = Assert.IsType<ScriptRunResultsResponseDto>(Assert.IsType<OkObjectResult>(byCustomer.Result!).Value);
    var customerRow = Assert.Single(customerPage.Items);
    Assert.Equal("zulu", customerRow.Alias);
    Assert.Equal("Postgres Customer", customerRow.CustomerName);
  }

  [Fact]
  public async Task SearchResults_OnlyReturnsRowsForDevicesTheCallerMayExecuteOn()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Result Filter Tenant",
      "reader@test.local",
      PermissionPresets.ScriptsManager);

    var allowedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var deniedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, caller.Id, scriptId, "Results");

    var run = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = DateTimeOffset.UtcNow,
    };
    db.ScriptRuns.Add(run);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      RunId = run.Id,
      DeviceId = allowedDevice.Id,
      DeviceName = "Allowed",
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Succeeded,
    });
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      RunId = run.Id,
      DeviceId = deniedDevice.Id,
      DeviceName = "Denied",
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Succeeded,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // The caller may execute scripts on one of the two devices the run reached.
    await SeedDeviceGrant(scope, caller.Id, tenant.Id, allowedDevice.Id, PermissionNames.DeviceScriptExecute);

    var result = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      run.Id,
      tenant.Id,
      new ScriptRunResultSearchRequestDto(),
      TestContext.Current.CancellationToken);
    var response = Assert.IsType<ScriptRunResultsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    var item = Assert.Single(response.Items);
    Assert.Equal(allowedDevice.Id, item.DeviceId);

    // The execute scope is part of the query, so the count describes the reachable rows and not the run.
    Assert.Equal(1, response.TotalItems);
  }

  [Fact]
  public async Task SearchResults_WhenFilteredByStatus_ReturnsOnlyTheMatchingRows()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Result Status Tenant",
      "result-status@test.local",
      PermissionPresets.TenantAdministrator);

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, caller.Id, scriptId, "Statuses");
    var (runId, _) = await SeedResultAsync(db, tenant.Id, scheduleId, device.Id, "Allowed", "output");

    var failedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      RunId = runId,
      DeviceId = failedDevice.Id,
      DeviceName = "Second",
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Failed,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await SeedDeviceGrant(scope, caller.Id, tenant.Id, device.Id, PermissionNames.DeviceScriptExecute);
    await SeedDeviceGrant(scope, caller.Id, tenant.Id, failedDevice.Id, PermissionNames.DeviceScriptExecute);

    var result = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      runId,
      tenant.Id,
      new ScriptRunResultSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunResult.Status),
            Operator = FilterOperator.Enum.Is,
            Value = nameof(ScriptRunResultStatus.Failed),
          }
        ],
      },
      TestContext.Current.CancellationToken);

    var response = Assert.IsType<ScriptRunResultsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    var item = Assert.Single(response.Items);
    Assert.Equal(ScriptRunResultStatus.Failed, item.Status);
    Assert.Equal(1, response.TotalItems);
  }

  [Fact]
  public async Task SearchResults_WhenSearchedByText_MatchesTheDeviceName()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Result Search Tenant",
      "result-search@test.local",
      PermissionPresets.TenantAdministrator);

    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, caller.Id, scriptId, "Search");
    var (runId, _) = await SeedResultAsync(db, tenant.Id, scheduleId, device.Id, "Front desk", "output");

    var otherDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      RunId = runId,
      DeviceId = otherDevice.Id,
      DeviceName = "Back office",
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Succeeded,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    await SeedDeviceGrant(scope, caller.Id, tenant.Id, device.Id, PermissionNames.DeviceScriptExecute);
    await SeedDeviceGrant(scope, caller.Id, tenant.Id, otherDevice.Id, PermissionNames.DeviceScriptExecute);

    var result = await controller.SearchResults(
      db,
      scope.ServiceProvider.GetRequiredService<IDeviceAccessScopeResolver>(),
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      runId,
      tenant.Id,
      new ScriptRunResultSearchRequestDto { SearchText = "front" },
      TestContext.Current.CancellationToken);

    var response = Assert.IsType<ScriptRunResultsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    var item = Assert.Single(response.Items);
    Assert.Equal("Front desk", item.DeviceName);
    Assert.Equal(1, response.TotalItems);
  }

  [Fact]
  public async Task SearchRuns_WhenARunHasASuccessAndACancelledRow_CountsItAsPartiallyCompleted()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Cancelled Tenant");
    var user = await scope.ServiceProvider.CreateTestUser(tenant.Id, "cancelled@test.local");
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Count.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Count schedule");
    var succeededDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var cancelledDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var run = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = DateTimeOffset.UtcNow,
    };
    db.ScriptRuns.Add(run);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = succeededDevice.Id,
      DeviceName = succeededDevice.Name,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Succeeded,
    });
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = cancelledDevice.Id,
      DeviceName = cancelledDevice.Name,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Cancelled,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var controller = await scope.CreateControllerWithServerPrincipal<ScriptSchedulesController>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>();

    var unfiltered = await controller.SearchRuns(
      db,
      logger,
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto(),
      TestContext.Current.CancellationToken);

    var item = Assert.Single(Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(unfiltered.Result!).Value).Items);

    // A cancelled row never ran, so it is a skip. The run is neither complete nor a clean success.
    Assert.Equal(ScriptRunStatus.PartiallyCompleted, item.Status);
    Assert.Equal(1, item.SkippedCount);

    // The status filter and the counter filter are separate predicates, so each one is checked on its own.
    var byStatus = await controller.SearchRuns(
      db,
      logger,
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunStatus),
            Operator = FilterOperator.Enum.Is,
            Value = nameof(ScriptRunStatus.PartiallyCompleted),
          }
        ],
      },
      TestContext.Current.CancellationToken);

    Assert.Equal(1, Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(byStatus.Result!).Value).TotalItems);

    var asCompleted = await controller.SearchRuns(
      db,
      logger,
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunStatus),
            Operator = FilterOperator.Enum.Is,
            Value = nameof(ScriptRunStatus.Completed),
          }
        ],
      },
      TestContext.Current.CancellationToken);

    Assert.Equal(0, Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(asCompleted.Result!).Value).TotalItems);

    var bySkippedCount = await controller.SearchRuns(
      db,
      logger,
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto
      {
        FilterDefinitions =
        [
          new ColumnFilter
          {
            PropertyName = nameof(ScriptRunDto.SkippedCount),
            Operator = FilterOperator.Number.GreaterThanOrEqual,
            Value = "1",
          }
        ],
      },
      TestContext.Current.CancellationToken);

    Assert.Equal(1, Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(bySkippedCount.Result!).Value).TotalItems);
  }

  [Fact]
  public async Task SearchRuns_WhenPaged_ReturnsThePageAndTheFullCount()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Run Page Tenant");
    var user = await scope.ServiceProvider.CreateTestUser(tenant.Id, "run-page@test.local");
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Page.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Paged schedule");

    for (var index = 0; index < 3; index++)
    {
      db.ScriptRuns.Add(new ScriptRun
      {
        TenantId = tenant.Id,
        ScheduleId = scheduleId,
        StartedAt = DateTimeOffset.UtcNow.AddMinutes(index),
      });
    }
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var controller = await scope.CreateControllerWithServerPrincipal<ScriptSchedulesController>();
    var result = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto { Page = 1, PageSize = 2 },
      TestContext.Current.CancellationToken);

    var dto = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    Assert.Single(dto.Items);
    Assert.Equal(3, dto.TotalItems);
  }

  [Fact]
  public async Task SearchRuns_WhenRowsAreWaitingExpiredAndCancelled_ReportsInProgressAndSkipped()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Run Counts Tenant");
    var user = await scope.ServiceProvider.CreateTestUser(tenant.Id, "run-counts@test.local");
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Count.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Count schedule");
    var waitingDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var skippedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var cancelledDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var run = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = scheduleId,
      StartedAt = DateTimeOffset.UtcNow,
    };
    db.ScriptRuns.Add(run);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = waitingDevice.Id,
      DeviceName = waitingDevice.Name,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Created,
    });
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = skippedDevice.Id,
      DeviceName = skippedDevice.Name,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Expired,
    });
    var deniedDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = deniedDevice.Id,
      DeviceName = deniedDevice.Name,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Unauthorized,
    });
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      DeviceId = cancelledDevice.Id,
      DeviceName = cancelledDevice.Name,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Cancelled,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var controller = await scope.CreateControllerWithServerPrincipal<ScriptSchedulesController>();
    var result = await controller.SearchRuns(
      db,
      scope.ServiceProvider.GetRequiredService<ILogger<ScriptSchedulesController>>(),
      scheduleId,
      tenant.Id,
      new ScriptRunSearchRequestDto(),
      TestContext.Current.CancellationToken);

    var dto = Assert.IsType<ScriptRunsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    var item = Assert.Single(dto.Items);
    Assert.Equal(1, dto.TotalItems);

    // A waiting row keeps the run in progress with no finish time. An expired job never ran, a denied
    // device was never reached, and a cancelled row was stopped, so all three are skips rather than failures.
    Assert.Equal(ScriptRunStatus.InProgress, item.Status);
    Assert.Equal(4, item.TotalTargets);
    Assert.Equal(3, item.SkippedCount);
    Assert.Null(item.FinishedAt);
  }

  [Fact]
  public async Task UpdateSchedule_RecordsBeforeAndAfterSnapshotsInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Update History Tenant",
      "update-history@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Nightly");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Renamed",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == scheduleId && x.ActionType == AuditLogActions.ScriptScheduleUpdated,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptSchedule, entry.TargetType);
    Assert.Equal(tenant.Id, entry.OwningTenantId);
    Assert.Equal(user.Id, entry.ActorPrincipalId);
    Assert.Contains("Nightly", entry.BeforeJson);
    Assert.Contains("Renamed", entry.AfterJson);
    Assert.Contains(device.Id.ToString(), entry.AfterJson);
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
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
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
  public async Task UpdateSchedule_WhenATargetCarriesAnotherKindId_StoresOnlyTheMatchingId()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Stray Id Tenant",
      "stray-id@test.local",
      PermissionPresets.ScriptsManager);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Stray");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    await SeedDeviceGrant(scope, user.Id, tenant.Id, device.Id, PermissionNames.DeviceScriptExecute);

    // Validation checks only the id the kind names, so a stray id from another kind would reach the
    // foreign keys unvalidated.
    var strayTagId = Guid.NewGuid();
    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Stray",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, strayTagId)]),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var stored = await db.ScriptSchedules
      .Include(x => x.Targets)
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    var target = Assert.Single(stored.Targets);
    Assert.Equal(device.Id, target.DeviceId);
    Assert.Null(target.TagId);
  }

  [Fact]
  public async Task UpdateSchedule_WhenATargetDeviceIsOutOfReach_ReturnsForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Update Reach Tenant",
      "update-reach@test.local",
      PermissionPresets.ScriptsManager);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Reach");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Reach",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);
  }

  // The stranded owner: a grant revoked after the schedule was created must not leave them unable to
  // stop or rename it. A disabled schedule runs nothing, and every save that enables it re-checks reach.
  [Fact]
  public async Task UpdateSchedule_WhenDisabling_TheReachCheckIsSkipped()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Disable Reach Tenant",
      "disable-reach@test.local",
      PermissionPresets.ScriptsManager);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Disable");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Disable",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        false,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var stored = await db.ScriptSchedules
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    Assert.False(stored.IsEnabled);
  }

  [Fact]
  public async Task UpdateSchedule_WhenOneTargetDeviceIsOutOfReach_ReturnsForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Partial Reach Tenant",
      "partial-reach@test.local",
      PermissionPresets.ScriptsManager);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var scheduleId = await CreateScheduleAsync(db, tenant.Id, user.Id, scriptId, "Partial");
    var reachableDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    var unreachableDevice = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    await SeedDeviceGrant(
      scope,
      user.Id,
      tenant.Id,
      reachableDevice.Id,
      PermissionNames.DeviceScriptExecute);

    var result = await controller.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Partial",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [
          new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, reachableDevice.Id, null, null),
          new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, unreachableDevice.Id, null, null),
        ]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status403Forbidden, problem.StatusCode);

    var stored = await db.ScriptSchedules
      .Include(x => x.Targets)
      .FirstAsync(x => x.Id == scheduleId, TestContext.Current.CancellationToken);
    Assert.Empty(stored.Targets);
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
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.DeviceGroup, null, Guid.NewGuid(), null)]),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
  }

  [Fact]
  public async Task UpdateSchedule_WhenTheAnchorMoves_ReStampsTheWindowOnTheNewLattice()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptSchedulesController>(
      "Anchor Tenant",
      "anchor@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(db, tenant.Id, "Run.ps1");
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);
    IReadOnlyList<ScriptScheduleTargetDto> targets =
      [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)];

    var created = await controller.Create(
      db,
      tenant.Id,
      new ScriptScheduleCreateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Hourly, _anchor, "UTC", true, targets),
      TestContext.Current.CancellationToken);
    var createdDto = Assert.IsType<ScriptScheduleDto>(
      Assert.IsType<CreatedAtActionResult>(created.Result).Value);

    Assert.Equal(17, createdDto.NextRunAt!.Value.Minute);

    var moved = new DateTime(2026, 1, 1, 0, 42, 0);
    var updated = await controller.Update(
      db,
      createdDto.Id,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Nightly", scriptId, ScriptRepeatInterval.Hourly, moved, "UTC", true, targets),
      TestContext.Current.CancellationToken);
    var updatedDto = Assert.IsType<ScriptScheduleDto>(Assert.IsType<OkObjectResult>(updated.Result).Value);

    Assert.Equal(42, updatedDto.NextRunAt!.Value.Minute);
  }

  [Fact]
  public async Task WriteEndpoints_WhenCallerIsNotTheCreator_StillSucceedWithTenantPermission()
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

    // A second writer in the same tenant. Ownership lives on the script and folder rows, not on who
    // typed the schedule, so any holder of the tenant schedule permission may repoint, trigger, or
    // remove it. The run still executes as the creator and is re-authorized per device at dispatch.
    var otherUser = await scope.ServiceProvider.CreateTestUser(tenant.Id, "other@test.local", PermissionPresets.TenantAdministrator);
    var otherController = await scope.CreateControllerWithUser<ScriptSchedulesController>(otherUser);

    var updateResult = await otherController.Update(
      db,
      scheduleId,
      tenant.Id,
      new ScriptScheduleUpdateRequestDto(
        "Repointed",
        scriptId,
        ScriptRepeatInterval.Hourly,
        _anchor,
        "UTC",
        true,
        [new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, device.Id, null, null)]),
      TestContext.Current.CancellationToken);
    Assert.IsType<OkObjectResult>(updateResult.Result);

    var runResult = await otherController.RunNow(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<AcceptedAtActionResult>(runResult.Result);

    var deleteResult = await otherController.Delete(db, scheduleId, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<NoContentResult>(deleteResult);

    Assert.False(await db.ScriptSchedules.AnyAsync(
      x => x.Id == scheduleId,
      TestContext.Current.CancellationToken));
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
      RepeatInterval = ScriptRepeatInterval.Hourly,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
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

  private static async Task<(Guid RunId, Guid ResultId)> SeedResultAsync(
    AppDb db,
    Guid tenantId,
    Guid scheduleId,
    Guid deviceId,
    string deviceName,
    string stdout,
    string? alias = null,
    string? customerName = null)
  {
    var run = new ScriptRun
    {
      TenantId = tenantId,
      ScheduleId = scheduleId,
      StartedAt = DateTimeOffset.UtcNow,
    };

    var result = new ScriptRunResult
    {
      TenantId = tenantId,
      Run = run,
      Alias = alias,
      CustomerName = customerName,
      DeviceId = deviceId,
      DeviceName = deviceName,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Succeeded,
      Stdout = stdout,
    };

    db.ScriptRuns.Add(run);
    db.ScriptRunResults.Add(result);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return (run.Id, result.Id);
  }

  private static async Task SeedTenantGrantAsync(
    IServiceScope scope,
    Guid userId,
    Guid tenantId,
    string permissionName)
  {
    using var grantScope = scope.ServiceProvider.CreateScope();
    await using var db = grantScope.ServiceProvider.GetRequiredService<AppDb>();
    db.PermissionAssignments.Add(PermissionAssignment.CreateGrant(
      PermissionPrincipalKind.User,
      userId,
      permissionName,
      PermissionScopeKind.Tenant,
      tenantId,
      tenantId,
      new PrincipalDescriptor(PrincipalType.User, userId, tenantId)));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }
}
