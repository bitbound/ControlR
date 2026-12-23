using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using ControlR.Web.Server.Services.Authorization.Capabilities;
using ControlR.Web.Server.Services.Scripts;
namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The boundaries the script library depends on: a folder from another tenant is not a folder, a
/// folder with contents is not deletable, and a move that would close a cycle is refused. Direct
/// controller calls bypass endpoint policies, so these cover the in-handler tenant resolution and
/// the explicit predicates rather than authorization.
/// </summary>
public class ScriptsV1ControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CreateFolder_TenantRoot_SameName_StillConflicts()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Tenant Collision Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    await CreateFolderAsync(controller, db, tenant.Id, "Ops");
    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptFolderCreateRequestDto("Ops", null),
      TestContext.Current.CancellationToken);

    // Null owners stay not-distinct, so two tenant-library folders cannot share a name at the root.
    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
  }

  [Fact]
  public async Task CreateFolder_WhenNameContainsSlash_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Slash Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptFolderCreateRequestDto("Ops / Nightly", null),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
  }

  [Fact]
  public async Task CreateScript_RecordsTheStoredBodyInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Create History Tenant",
      "create-history@test.local",
      PermissionPresets.TenantAdministrator);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == scriptId && x.ActionType == AuditLogActions.ScriptCreated,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptDefinition, entry.TargetType);
    Assert.Equal(tenant.Id, entry.OwningTenantId);
    Assert.Equal(user.Id, entry.ActorPrincipalId);
    Assert.Contains("Write-Host", entry.AfterJson);
    Assert.Null(entry.BeforeJson);
  }

  [Fact]
  public async Task CreateScript_WhenContentIsNull_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Null Content Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    // An explicit JSON null binds to the non-nullable parameter; the handler must refuse it.
    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Run.ps1", null, null!, null, 60),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
  }

  [Fact]
  public async Task CreateScript_WhenDescriptionTooLong_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Description Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    // The description column is varchar(1000); one character past it must be a 400, not a save.
    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Run.ps1", new string('x', 1001), "Write-Host 'hi'", null, 60),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
  }

  [Fact]
  public async Task CreateScript_WhenFolderBelongsToAnotherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenantA, _) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Tenant A",
      "owner-a@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenantA.Id, "Ops");

    var otherTenant = await scope.ServiceProvider.CreateTestTenant("Tenant B");
    var scriptController = await scope.CreateControllerWithServerPrincipal<ScriptsController>();

    var result = await scriptController.Create(
      db,
      otherTenant.Id,
      new ScriptCreateRequestDto("Run.ps1", null, "Write-Host 'hi'", folderId, 60),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  [InlineData(DtoLimits.ScriptTimeoutSecondsMax + 1)]
  public async Task CreateScript_WhenTimeoutIsOutsideTheAcceptedRange_ReturnsBadRequest(int timeoutSeconds)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Timeout Range Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Run.ps1", null, "Write-Host 'hi'", null, timeoutSeconds),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
    Assert.Empty(await db.ScriptDefinitions.ToListAsync(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData(DtoLimits.ScriptTimeoutSecondsMin)]
  [InlineData(DtoLimits.ScriptTimeoutSecondsMax)]
  public async Task CreateScript_WhenTimeoutSitsOnABoundary_StoresItAndReturnsIt(int timeoutSeconds)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Timeout Bounds Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Run.ps1", null, "Write-Host 'hi'", null, timeoutSeconds),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    var response = Assert.IsType<ScriptResponseDto>(created.Value);
    Assert.Equal(timeoutSeconds, response.TimeoutSeconds);

    var stored = await db.ScriptDefinitions.SingleOrDefaultAsync(
      x => x.Id == response.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(timeoutSeconds, stored!.TimeoutSeconds);
  }

  [Fact]
  public async Task DeleteFolder_WhenFolderStillHasContents_ReturnsConflict()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Contents Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", folderId);

    var result = await folderController.Delete(
      db,
      folderId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result);
    Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);

    Assert.NotNull(await db.ScriptFolders.FindAsync([folderId], TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task DeleteScript_RecordsTheDeletedBodyInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Delete History Tenant",
      "delete-history@test.local",
      PermissionPresets.TenantAdministrator);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    var result = await controller.Delete(
      db,
      scope.ServiceProvider.GetRequiredService<IAuthorizationService>(),
      scriptId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == scriptId && x.ActionType == AuditLogActions.ScriptDeleted,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptDefinition, entry.TargetType);
    Assert.Equal(tenant.Id, entry.OwningTenantId);
    Assert.Contains("Write-Host", entry.BeforeJson);
    Assert.Null(entry.AfterJson);
  }

  [Fact]
  public async Task DeleteScript_WhenAScheduleReferencesIt_AndTheCallerCannotWriteSchedules_ReturnsForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-in-use@test.local",
      presets: []);

    // Script write and delete alone are not enough once a schedule rides on the script.
    // Stopping the schedule is a schedule edit, so the write permission is the one that matters.
    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);
    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsDelete);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);

    var schedule = NewSchedule(tenant.Id, user.Id, scriptId, "Uses the script");
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Delete(
      db,
      scope.ServiceProvider.GetRequiredService<IAuthorizationService>(),
      scriptId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result);
    Assert.True(await db.ScriptDefinitions.AnyAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken));
    Assert.True(await db.ScriptSchedules.AnyAsync(x => x.Id == schedule.Id, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task DeleteScript_WhenAScheduleReferencesIt_AndTheCallerCanWriteSchedules_KeepsTheScheduleStoppedWithoutItsScript()
  {
    // Relational, because the SetNull foreign key and the conditional delete translate to real SQL here.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Script In Use Tenant",
      "script-in-use@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);

    var schedule = NewSchedule(tenant.Id, user.Id, scriptId, "Uses the script");
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var run = new ScriptRun
    {
      TenantId = tenant.Id,
      ScheduleId = schedule.Id,
      ScriptId = scriptId,
      ScriptContent = "Write-Host 'hi'",
      TimeoutSeconds = 60,
      StartedAt = testApp.TimeProvider.GetUtcNow(),
    };
    db.ScriptRuns.Add(run);
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenant.Id,
      Run = run,
      StartedAt = run.StartedAt,
      Status = ScriptRunResultStatus.Created,
    });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Delete(
      db,
      scope.ServiceProvider.GetRequiredService<IAuthorizationService>(),
      scriptId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);
    Assert.False(await db.ScriptDefinitions.AnyAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken));

    // The stop was a bulk update the tracker never saw, so the stale instances are dropped before asserting.
    db.ChangeTracker.Clear();
    var kept = await db.ScriptSchedules.FirstOrDefaultAsync(
      x => x.Id == schedule.Id,
      TestContext.Current.CancellationToken);

    Assert.NotNull(kept);
    Assert.Null(kept.ScriptId);
    Assert.False(kept.IsEnabled);
    Assert.True(await db.ScriptRuns.AnyAsync(x => x.Id == run.Id, TestContext.Current.CancellationToken));

    var cancelled = await db.ScriptRunResults
      .Where(x => x.RunId == run.Id)
      .Select(x => new { x.Status, x.Reason })
      .SingleAsync(TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Cancelled, cancelled.Status);
    Assert.Equal(ScriptsController.ScriptDeletedReason, cancelled.Reason);
  }

  [Fact]
  public async Task DeleteScript_WhenNoScheduleReferencesIt_RemovesScriptWithoutTheScheduleWritePermission()
  {
    // Relational so the conditional delete's schedule-absence guard translates to real SQL.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-delete@test.local",
      presets: []);
    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);
    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsDelete);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Unscheduled.ps1", null);

    var result = await controller.Delete(
      db,
      scope.ServiceProvider.GetRequiredService<IAuthorizationService>(),
      scriptId,
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);
    Assert.False(await db.ScriptDefinitions.AnyAsync(
      x => x.Id == scriptId,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task GetAllScripts_ReturnsOnlyTheCallingTenantsScripts()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controllerA, tenantA, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Tenant A",
      "owner-a@test.local",
      PermissionPresets.TenantAdministrator);
    await CreateScriptAsync(controllerA, db, tenantA.Id, "Alpha.ps1", null);

    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");
    var serverController = await scope.CreateControllerWithServerPrincipal<ScriptsController>();
    await CreateScriptAsync(serverController, db, tenantB.Id, "Beta.ps1", null);

    var result = await controllerA.GetAll(db, tenantA.Id, null, null, TestContext.Current.CancellationToken);
    var response = Assert.IsType<ScriptsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    Assert.Single(response.Items);
    Assert.Equal("Alpha.ps1", response.Items[0].Name);
  }

  [Fact]
  public async Task GetAllScripts_WhenSearchContainsWildcard_MatchesLiterally()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Search Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    await CreateScriptAsync(controller, db, tenant.Id, "Report100%.ps1", null);
    await CreateScriptAsync(controller, db, tenant.Id, "Report100.ps1", null);

    // '%' is user text, not a wildcard: only the name literally containing "100%" matches.
    var result = await controller.GetAll(db, tenant.Id, null, "100%", TestContext.Current.CancellationToken);
    var response = Assert.IsType<ScriptsResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);

    Assert.Single(response.Items);
    Assert.Equal("Report100%.ps1", response.Items[0].Name);
  }

  [Fact]
  public async Task GetDependentSchedules_ReturnsOnlyThatScriptsSchedules()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Dependents Tenant",
      "dependents@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);
    var otherScriptId = await CreateScriptAsync(controller, db, tenant.Id, "Other.ps1", null);

    db.ScriptSchedules.AddRange(
      NewSchedule(tenant.Id, user.Id, scriptId, "Weekly"),
      NewSchedule(tenant.Id, user.Id, scriptId, "Nightly"),
      NewSchedule(tenant.Id, user.Id, otherScriptId, "Other schedule"));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.GetDependentSchedules(db, scriptId, tenant.Id, TestContext.Current.CancellationToken);

    var dto = Assert.IsType<DependentSchedulesResponseDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    Assert.Equal(["Nightly", "Weekly"], dto.Items.Select(x => x.Name));
  }

  [Fact]
  public async Task GetScript_AnotherUsersPersonalScript_OnlyReadableWithOthersRead()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Personal Read Tenant",
      "reader@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsRead);

    var owner = await scope.ServiceProvider.CreateTestUser(tenant.Id, "owner@test.local");
    var script = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Private.ps1",
      Content = "Write-Host 'secret'",
      OwnerUserId = owner.Id,
    };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // scripts.read covers the tenant library, not another user's personal one.
    var denied = await controller.Get(db, script.Id, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<NotFoundResult>(denied.Result);

    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsOthersRead);
    var allowed = await controller.Get(db, script.Id, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<OkObjectResult>(allowed.Result);
  }

  [Fact]
  public async Task MoveAndUpdate_WhenFolderOwnedByAnotherUser_ReturnsConflict()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Owner Mismatch Tenant",
      "owner-a@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsSelfWrite);

    var otherUser = await scope.ServiceProvider.CreateTestUser(tenant.Id, "owner-b@test.local");
    var otherFolder = new ScriptFolder { TenantId = tenant.Id, Name = "Theirs", OwnerUserId = otherUser.Id };
    db.ScriptFolders.Add(otherFolder);

    var script = new ScriptDefinition
    {
      TenantId = tenant.Id,
      Name = "Mine.ps1",
      Content = "Write-Host 'hi'",
      OwnerUserId = caller.Id,
    };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    // A personal script stays in its owner's library. Filing it into another user's folder is a
    // conflict, not a silent transfer.
    var move = await controller.Move(
      db,
      script.Id,
      tenant.Id,
      new ScriptMoveRequestDto(otherFolder.Id),
      TestContext.Current.CancellationToken);
    var moveProblem = Assert.IsType<ObjectResult>(move);
    Assert.Equal(StatusCodes.Status409Conflict, moveProblem.StatusCode);

    var update = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      script.Id,
      tenant.Id,
      new ScriptUpdateRequestDto("Mine.ps1", null, "Write-Host 'hi'", otherFolder.Id, 120, null),
      TestContext.Current.CancellationToken);
    var updateProblem = Assert.IsType<ObjectResult>(update.Result);
    Assert.Equal(StatusCodes.Status409Conflict, updateProblem.StatusCode);

    var stored = await db.ScriptDefinitions.FindAsync([script.Id], TestContext.Current.CancellationToken);
    Assert.Null(stored?.FolderId);
  }

  [Fact]
  public async Task MoveScript_RecordsTheFolderChangeInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Move History Tenant",
      "move-history@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var controller = await scope.CreateControllerWithUser<ScriptsController>(user);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    var result = await controller.Move(
      db,
      scriptId,
      tenant.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == scriptId && x.ActionType == AuditLogActions.ScriptMoved,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptDefinition, entry.TargetType);
    Assert.Contains(folderId.ToString(), entry.AfterJson);
    Assert.DoesNotContain(folderId.ToString(), entry.BeforeJson);
  }

  [Fact]
  public async Task MoveScript_Succeeds()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Move Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    var scriptId = await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", null);

    var result = await scriptController.Move(
      db,
      scriptId,
      tenant.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    // The response carries the stamped version and nothing else: the move is gated on scripts write
    // alone, and the script body is read-gated, so the body must not travel.
    var ok = Assert.IsType<OkObjectResult>(result);
    var response = Assert.IsType<ScriptMoveResponseDto>(ok.Value);

    var stored = await db.ScriptDefinitions.FindAsync([scriptId], TestContext.Current.CancellationToken);
    Assert.NotNull(stored);
    Assert.Equal(folderId, stored.FolderId);
    Assert.Equal("Write-Host 'hi'", stored.Content);
    Assert.Equal(stored.UpdatedAt, response.UpdatedAt);
  }

  [Fact]
  public async Task MoveScript_ThenSaveWithTheReturnedVersion_SucceedsOnPostgres()
  {
    // The stamp the move returns must survive the round trip through Postgres at the same precision
    // the echo comparison uses, or every move-then-save would conflict on the mover's own move.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Move Save Tenant",
      "move-save@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    var scriptId = await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", null);

    var moved = await scriptController.Move(
      db,
      scriptId,
      tenant.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);
    var movedVersion = Assert.IsType<ScriptMoveResponseDto>(Assert.IsType<OkObjectResult>(moved).Value);

    var saved = await scriptController.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Run.ps1", null, "edited after the move", folderId, 60, movedVersion.UpdatedAt),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(saved.Result);
  }

  [Fact]
  public async Task MoveScript_ToRoot_ClearsFolder()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Root Move Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    var scriptId = await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", folderId);

    var result = await scriptController.Move(
      db,
      scriptId,
      tenant.Id,
      new ScriptMoveRequestDto(null),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result);

    var stored = await db.ScriptDefinitions.FindAsync([scriptId], TestContext.Current.CancellationToken);
    Assert.Null(stored?.FolderId);
  }

  [Fact]
  public async Task MoveScript_ToRoot_WhenNameTakenAtRoot_ReturnsConflict()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Root Move Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    var folderScriptId = await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", folderId);
    await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", null);

    var result = await scriptController.Move(
      db,
      folderScriptId,
      tenant.Id,
      new ScriptMoveRequestDto(null),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result);
    Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);

    var script = await db.ScriptDefinitions.FindAsync([folderScriptId], TestContext.Current.CancellationToken);
    Assert.Equal(folderId, script?.FolderId);
  }

  [Fact]
  public async Task MoveScript_WhenAlreadyInTargetFolder_ReturnsTheStampedVersion()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Idempotent Move Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    var scriptId = await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", folderId);

    // The self-exclusion in the name check is what makes a retry of an already-applied move
    // succeed rather than answer 409 against the script's own name.
    var result = await scriptController.Move(
      db,
      scriptId,
      tenant.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result);
  }

  [Fact]
  public async Task MoveScript_WhenNameTakenInTargetFolder_ReturnsConflict()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenant, user) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Move Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenant.Id, "Ops");

    var scriptController = await scope.CreateControllerWithUser<ScriptsController>(user);
    var rootScriptId = await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", null);
    await CreateScriptAsync(scriptController, db, tenant.Id, "Run.ps1", folderId);

    var result = await scriptController.Move(
      db,
      rootScriptId,
      tenant.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result);
    Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);

    var script = await db.ScriptDefinitions.FindAsync([rootScriptId], TestContext.Current.CancellationToken);
    Assert.Null(script?.FolderId);
  }

  [Fact]
  public async Task MoveScript_WhenScriptBelongsToAnotherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenantA, _) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Tenant A",
      "owner-a@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenantA.Id, "Ops");

    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");
    var serverController = await scope.CreateControllerWithServerPrincipal<ScriptsController>();
    var scriptBId = await CreateScriptAsync(serverController, db, tenantB.Id, "Run.ps1", null);

    // A server principal resolves unfiltered, so only the explicit tenant predicate on the script
    // keeps Tenant A's request from filing Tenant B's script into A's folder.
    var result = await serverController.Move(
      db,
      scriptBId,
      tenantA.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task MoveScript_WhenTargetFolderBelongsToAnotherTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (folderController, tenantA, _) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Tenant A",
      "owner-a@test.local",
      PermissionPresets.TenantAdministrator);
    var folderId = await CreateFolderAsync(folderController, db, tenantA.Id, "Ops");

    var otherTenant = await scope.ServiceProvider.CreateTestTenant("Tenant B");
    var scriptController = await scope.CreateControllerWithServerPrincipal<ScriptsController>();
    var scriptId = await CreateScriptAsync(scriptController, db, otherTenant.Id, "Run.ps1", null);

    var result = await scriptController.Move(
      db,
      scriptId,
      otherTenant.Id,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
  }

  [Fact]
  public async Task PersonalRootFolders_TwoUsers_SameName_BothPersist()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var tenant = await scope.ServiceProvider.CreateTestTenant("Collision Tenant");
    var first = await scope.ServiceProvider.CreateTestUser(tenant.Id, "first@test.local");
    var second = await scope.ServiceProvider.CreateTestUser(tenant.Id, "second@test.local");

    // OwnerUserId is part of the unique key, so two users in one tenant can each own a root folder named Ops.
    db.ScriptFolders.Add(new ScriptFolder { TenantId = tenant.Id, Name = "Ops", OwnerUserId = first.Id });
    db.ScriptFolders.Add(new ScriptFolder { TenantId = tenant.Id, Name = "Ops", OwnerUserId = second.Id });
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    Assert.Equal(2, await db.ScriptFolders.CountAsync(
      x => x.TenantId == tenant.Id && x.Name == "Ops",
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task UpdateFolder_WhenNewParentIsItsOwnDescendant_ReturnsConflict()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "Cycle Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);

    var parentId = await CreateFolderAsync(controller, db, tenant.Id, "Parent");
    var childId = await CreateFolderAsync(controller, db, tenant.Id, "Child", parentId);

    var result = await controller.Update(
      db,
      parentId,
      tenant.Id,
      new ScriptFolderUpdateRequestDto("Parent", childId),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);

    var parent = await db.ScriptFolders.FindAsync([parentId], TestContext.Current.CancellationToken);
    Assert.Null(parent?.ParentId);
  }

  [Fact]
  public async Task UpdateScript_RecordsBeforeAndAfterSnapshotsInTheAuditLog()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Update History Tenant",
      "update-history@test.local",
      PermissionPresets.TenantAdministrator);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Run.ps1", null, "Write-Host 'rewritten'", null, 60, null),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var entry = await db.AuditLogs.AsNoTracking().SingleAsync(
      x => x.TargetId == scriptId && x.ActionType == AuditLogActions.ScriptUpdated,
      TestContext.Current.CancellationToken);

    Assert.Equal(AuditLogTargetTypes.ScriptDefinition, entry.TargetType);
    Assert.Equal(tenant.Id, entry.OwningTenantId);
    Assert.Equal(user.Id, entry.ActorPrincipalId);
    Assert.Contains("Write-Host", entry.BeforeJson);
    Assert.DoesNotContain("rewritten", entry.BeforeJson);
    Assert.Contains("rewritten", entry.AfterJson);
  }

  [Fact]
  public async Task UpdateScript_WhenAScheduleTargetsADeviceTheCallerCannotRunScriptsOn_ReturnsForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-reach@test.local",
      presets: []);

    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);

    // The schedule belongs to a second user who does hold device reach, so the gate cannot
    // pass by evaluating the creator instead of the caller.
    var creator = await scope.ServiceProvider.CreateTestUser(
      tenant.Id,
      "script-reach-creator@test.local",
      PermissionPresets.DeviceSuperUser);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var schedule = NewSchedule(tenant.Id, creator.Id, scriptId, "Uses the script");
    schedule.Targets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Scheduled.ps1", null, "Write-Host 'rewritten'", null, 60, null),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(result.Result, StatusCodes.Status403Forbidden, "Forbidden.");

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.Equal("Write-Host 'hi'", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenOnlyTheNameChangesAndAScheduleIsUnreachable_Succeeds()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-rename@test.local",
      presets: []);

    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var schedule = NewSchedule(tenant.Id, user.Id, scriptId, "Uses the script");
    schedule.Targets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Renamed.ps1", null, "Write-Host 'hi'", null, 60, null),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.Equal("Write-Host 'hi'", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenOnlyTheTimeoutChangesAndAScheduleIsUnreachable_ReturnsForbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-timeout@test.local",
      presets: []);

    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var schedule = NewSchedule(tenant.Id, user.Id, scriptId, "Uses the script");
    schedule.Targets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Scheduled.ps1", null, "Write-Host 'hi'", null, 120, null),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(result.Result, StatusCodes.Status403Forbidden, "Forbidden.");

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.Equal("Write-Host 'hi'", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenTheCallerCanReachTheSchedulesDevices_RewritesTheBody()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-reach-allowed@test.local",
      presets: []);

    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);
    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.DeviceScriptExecute);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var schedule = NewSchedule(tenant.Id, user.Id, scriptId, "Uses the script");
    schedule.Targets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Scheduled.ps1", null, "Write-Host 'rewritten'", null, 60, null),
      TestContext.Current.CancellationToken);

    Assert.IsType<OkObjectResult>(result.Result);

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.Equal("Write-Host 'rewritten'", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenTheEchoedVersionIsStale_ReturnsConflict()
  {
    // The relational path is the only one that proves the echo predicate's SQL, including the null
    // match against a never-updated script and the mismatch once the first save has stamped a version.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Stale Echo Tenant",
      "stale-echo@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    // The first save wins and stamps the row; the second editor still holds the pre-edit version.
    var first = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Run.ps1", null, "first edit", null, 60, null),
      TestContext.Current.CancellationToken);
    Assert.IsType<OkObjectResult>(first.Result);

    var second = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Run.ps1", null, "second edit", null, 60, null),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(second.Result);
    Assert.Equal(StatusCodes.Status412PreconditionFailed, problem.StatusCode);

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .SingleAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.Equal("first edit", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenTheEchoedVersionMatches_StampsTheRow()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Matched Echo Tenant",
      "matched-echo@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Run.ps1", null, "edited", null, 60, null),
      TestContext.Current.CancellationToken);

    var ok = Assert.IsType<OkObjectResult>(result.Result);
    var response = Assert.IsType<ScriptResponseDto>(ok.Value);
    Assert.NotNull(response.UpdatedAt);

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .SingleAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.NotNull(stored.UpdatedAt);
    Assert.Equal("edited", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenTheOnlyDependentScheduleIsDisabled_StillRequiresReach()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, user) = await scope.CreateControllerWithTestData<ScriptsController>(
      userEmail: "script-disabled@test.local",
      presets: []);

    await SeedTenantGrantAsync(scope, user.Id, tenant.Id, PermissionNames.TenantScriptsWrite);

    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Scheduled.ps1", null);
    var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

    var schedule = NewSchedule(tenant.Id, user.Id, scriptId, "Uses the script");
    schedule.IsEnabled = false;
    schedule.Targets.Add(new ScriptScheduleTarget
    {
      TenantId = tenant.Id,
      Kind = ScriptScheduleTargetKind.Device,
      DeviceId = device.Id,
    });
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Scheduled.ps1", null, "Write-Host 'rewritten'", null, 60, null),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(result.Result, StatusCodes.Status403Forbidden, "Forbidden.");

    var stored = await db.ScriptDefinitions
      .AsNoTracking()
      .FirstAsync(x => x.Id == scriptId, TestContext.Current.CancellationToken);
    Assert.Equal("Write-Host 'hi'", stored.Content);
  }

  [Fact]
  public async Task UpdateScript_WhenTimeoutChanges_StoresTheNewValue()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Timeout Update Tenant",
      "owner@test.local",
      PermissionPresets.TenantAdministrator);
    var scriptId = await CreateScriptAsync(controller, db, tenant.Id, "Run.ps1", null);

    var result = await controller.Update(
      db,
      scope.ServiceProvider.GetRequiredService<IScriptReachGate>(),
      scope.ServiceProvider.GetRequiredService<IScriptScheduleTargetResolver>(),
      scriptId,
      tenant.Id,
      new ScriptUpdateRequestDto("Run.ps1", null, "Write-Host 'hi'", null, 4321, null),
      TestContext.Current.CancellationToken);

    var ok = Assert.IsType<OkObjectResult>(result.Result);
    var response = Assert.IsType<ScriptResponseDto>(ok.Value);
    Assert.Equal(4321, response.TimeoutSeconds);

    var stored = await db.ScriptDefinitions.SingleOrDefaultAsync(
      x => x.Id == scriptId,
      TestContext.Current.CancellationToken);
    Assert.Equal(4321, stored!.TimeoutSeconds);
  }

  private static async Task<Guid> CreateFolderAsync(
    ScriptFoldersController controller,
    AppDb db,
    Guid tenantId,
    string name,
    Guid? parentId = null)
  {
    var result = await controller.Create(
      db,
      tenantId,
      new ScriptFolderCreateRequestDto(name, parentId),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    return ((ScriptFolderResponseDto)created.Value!).Id;
  }

  private static async Task<Guid> CreateScriptAsync(
    ScriptsController controller,
    AppDb db,
    Guid tenantId,
    string name,
    Guid? folderId)
  {
    var result = await controller.Create(
      db,
      tenantId,
      new ScriptCreateRequestDto(name, null, "Write-Host 'hi'", folderId, 60),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    return ((ScriptResponseDto)created.Value!).Id;
  }

  private static ScriptSchedule NewSchedule(Guid tenantId, Guid userId, Guid scriptId, string name)
  {
    return new ScriptSchedule
    {
      TenantId = tenantId,
      CreatedById = userId,
      ScriptId = scriptId,
      Name = name,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
    };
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
