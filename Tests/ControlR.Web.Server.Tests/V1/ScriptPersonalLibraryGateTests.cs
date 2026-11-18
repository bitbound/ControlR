using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The personal-library gate. Holding tenant.scripts.self.write is what gives a user a personal
/// library at all, so a caller without it cannot create into it even when they hold the tenant
/// library write permission. These call the handlers directly, where the in-handler owner gate runs.
/// </summary>
public class ScriptPersonalLibraryGateTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CreatePersonalFolder_WithoutSelfWrite_Forbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptFoldersController>(
      "No Self Write Folder Tenant",
      "writer@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsWrite);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptFolderCreateRequestDto("Mine", null, Personal: true),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);
    Assert.False(await db.ScriptFolders.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreatePersonalScript_IntoTenantFolder_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Personal Into Tenant Tenant",
      "owner@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsSelfWrite);

    var tenantFolder = new ScriptFolder { TenantId = tenant.Id, Name = "Shared", OwnerUserId = null };
    db.ScriptFolders.Add(tenantFolder);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Mine.ps1", null, "Write-Host 'hi'", tenantFolder.Id, Personal: true),
      TestContext.Current.CancellationToken);

    // An explicit personal request must not be silently published into the tenant library.
    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);

    Assert.False(await db.ScriptDefinitions.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreatePersonalScript_WithoutSelfWrite_Forbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptsController>(
      "No Self Write Tenant",
      "writer@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsRead);
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsWrite);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Mine.ps1", null, "Write-Host 'hi'", null, Personal: true),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);
    Assert.False(await db.ScriptDefinitions.AnyAsync(
      x => x.TenantId == tenant.Id,
      TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreatePersonalScript_WithSelfWrite_OwnedByCaller()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var (controller, tenant, caller) = await scope.CreateControllerWithTestData<ScriptsController>(
      "Self Write Tenant",
      "owner@test.local");
    await SeedTenantGrantAsync(scope, caller.Id, tenant.Id, PermissionNames.TenantScriptsSelfWrite);

    var result = await controller.Create(
      db,
      tenant.Id,
      new ScriptCreateRequestDto("Mine.ps1", null, "Write-Host 'hi'", null, Personal: true),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    var dto = Assert.IsType<ScriptResponseDto>(created.Value);
    Assert.Equal(caller.Id, dto.OwnerUserId);

    var stored = await db.ScriptDefinitions.AsNoTracking().FirstAsync(
      x => x.Id == dto.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(caller.Id, stored.OwnerUserId);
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
      new PrincipalDescriptor(PrincipalType.User, userId, tenantId, "test")));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }
}
