using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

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
      new ScriptCreateRequestDto("Run.ps1", null, "Write-Host 'hi'", folderId),
      TestContext.Current.CancellationToken);

    var problem = Assert.IsType<ObjectResult>(result.Result);
    Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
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
      new ScriptCreateRequestDto(name, null, "Write-Host 'hi'", folderId),
      TestContext.Current.CancellationToken);

    var created = Assert.IsType<CreatedAtActionResult>(result.Result);
    return ((ScriptResponseDto)created.Value!).Id;
  }
}
