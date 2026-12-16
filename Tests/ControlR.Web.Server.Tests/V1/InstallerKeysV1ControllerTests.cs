using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// Tenant isolation and creator-ownership behavior of the V1 installer-keys endpoints.
/// Direct controller calls bypass endpoint policies (authorization middleware), so these
/// exercise the in-handler tenant resolution, the manager ownership checks, and the
/// collapse of creator-mismatch failures into 404.
/// </summary>
public class InstallerKeysV1ControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Theory]
  [InlineData(InstallerKeyType.UsageBased)]
  [InlineData(InstallerKeyType.TimeBased)]
  public async Task Create_WhenRetiredTypeNameGiven_SucceedsAndReportsLimited(InstallerKeyType declaredType)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Key Tenant",
      "limits@test.local");

    var result = await controller.Create(new CreateInstallerKeyRequestDto(
      tenant.Id,
      declaredType,
      AllowedUses: 3));

    var response = Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    Assert.Equal(InstallerKeyType.Limited, response.KeyType);
  }

  [Theory]
  [InlineData(InstallerKeyType.Persistent)]
  [InlineData(InstallerKeyType.Unknown)]
  public async Task Create_WhenTypeIsPersistentOrOmitted_CreatesAKeyWithNoLimits(InstallerKeyType declaredType)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Key Tenant",
      "limits@test.local");

    var result = await controller.Create(new CreateInstallerKeyRequestDto(tenant.Id, declaredType));

    var response = Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    Assert.Equal(InstallerKeyType.Persistent, response.KeyType);
    Assert.Null(response.AllowedUses);
    Assert.Null(response.Expiration);
  }

  [Fact]
  public async Task Create_WithRevokePolicy_ReturnsTheFlagsOnTheResponse()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Policy Tenant",
      "policyowner@test.local");

    // Three booleans cannot be pairwise distinct, so one pattern cannot expose every transposition.
    var first = await CreateKeyWithPolicyAsync(controller, tenant.Id, revokeBlocksAuth: true, revokeAutoUninstalls: false, autoDelete: true);
    var second = await CreateKeyWithPolicyAsync(controller, tenant.Id, revokeBlocksAuth: false, revokeAutoUninstalls: true, autoDelete: true);

    AssertPolicy((first.RevokeBlocksAuth, first.RevokeAutoUninstalls, first.AutoDelete), blocksAuth: true, autoUninstalls: false, autoDelete: true);
    AssertPolicy((second.RevokeBlocksAuth, second.RevokeAutoUninstalls, second.AutoDelete), blocksAuth: false, autoUninstalls: true, autoDelete: true);

    var listResult = await controller.GetAll(tenant.Id, TestContext.Current.CancellationToken);
    var items = Assert.IsType<InstallerKeysResponseDto>(Assert.IsType<OkObjectResult>(listResult.Result!).Value).Items;
    var listedFirst = Assert.Single(items, x => x.Id == first.Id);
    var listedSecond = Assert.Single(items, x => x.Id == second.Id);
    AssertPolicy((listedFirst.RevokeBlocksAuth, listedFirst.RevokeAutoUninstalls, listedFirst.AutoDelete), blocksAuth: true, autoUninstalls: false, autoDelete: true);
    AssertPolicy((listedSecond.RevokeBlocksAuth, listedSecond.RevokeAutoUninstalls, listedSecond.AutoDelete), blocksAuth: false, autoUninstalls: true, autoDelete: true);

    static void AssertPolicy((bool RevokeBlocksAuth, bool RevokeAutoUninstalls, bool AutoDelete) actual, bool blocksAuth, bool autoUninstalls, bool autoDelete)
    {
      Assert.Equal(blocksAuth, actual.RevokeBlocksAuth);
      Assert.Equal(autoUninstalls, actual.RevokeAutoUninstalls);
      Assert.Equal(autoDelete, actual.AutoDelete);
    }
  }

  [Fact]
  public async Task Delete_WhenCallerHasOthersReadWithoutOthersWrite_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (ownerController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "readonlyowner@test.local");
    var keyId = await CreateKeyAsync(ownerController, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "readonlyother@test.local");
    await GrantTenantPermissions(services, tenant.Id, userB.Id, PermissionNames.InstallerKeyOthersRead);
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);

    // Reading every key in the tenant must not carry the ability to rename or delete them.
    var result = await controllerB.Delete(keyId, tenant.Id, TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task Delete_WhenCallerHasOthersWrite_RemovesAnotherUsersKey()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (ownerController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "managedowner@test.local");
    var keyId = await CreateKeyAsync(ownerController, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "manager@test.local");
    await GrantTenantPermissions(services, tenant.Id, userB.Id, PermissionNames.InstallerKeyOthersWrite);
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);

    var result = await controllerB.Delete(keyId, tenant.Id, TestContext.Current.CancellationToken);

    Assert.IsType<NoContentResult>(result);
  }

  [Fact]
  public async Task Delete_WhenKeyWasCreatedByAnotherUser_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (ownerController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "keyowner@test.local");
    var keyId = await CreateKeyAsync(ownerController, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "deleter@test.local");
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);

    var result = await controllerB.Delete(keyId, tenant.Id, TestContext.Current.CancellationToken);

    // Creator mismatch must be indistinguishable from a nonexistent key.
    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task Delete_WithServerPrincipal_RemovesAnotherUsersKey()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (ownerController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "sakeyowner@test.local");
    var keyId = await CreateKeyAsync(ownerController, tenant.Id);

    var serverController = await scope.CreateControllerWithServerPrincipal<InstallerKeysController>();
    var deleteResult = await serverController.Delete(keyId, tenant.Id, TestContext.Current.CancellationToken);
    Assert.IsType<NoContentResult>(deleteResult);

    var listResult = await serverController.GetAll(tenant.Id, TestContext.Current.CancellationToken);
    var response = Assert.IsType<InstallerKeysResponseDto>(Assert.IsType<OkObjectResult>(listResult.Result!).Value);
    Assert.Empty(response.Items);
  }

  [Fact]
  public async Task GetAll_WhenADeviceReferencesTheKey_ReportsTheBlockedDeleteReason()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Blocked Delete Tenant",
      "blockedowner@test.local");
    var keyId = await CreateKeyAsync(controller, tenant.Id);

    var device = await services.CreateTestDevice(tenant.Id);
    await using (var db = scope.ServiceProvider.GetRequiredService<AppDb>())
    {
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
      storedDevice.AgentInstallerKeyId = keyId;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var key = await GetKeyAsync(controller, tenant.Id, keyId);

    Assert.False(key.CanDelete);
    Assert.Equal("Key is in use by 1 device. Revoke it instead.", key.DeleteBlockedReason);
    Assert.Equal(1, key.DeviceCount);
  }

  [Fact]
  public async Task GetAll_WhenAllowedUsesAreSpent_ReportsExhausted()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Spent Tenant",
      "spentowner@test.local");

    var created = Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(
      Assert.IsType<OkObjectResult>((await controller.Create(new CreateInstallerKeyRequestDto(
        tenant.Id,
        InstallerKeyType.UsageBased,
        AllowedUses: 1))).Result!).Value);

    var keyManager = scope.ServiceProvider.GetRequiredService<IAgentInstallerKeyManager>();
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, created.Id);

    var key = await GetKeyAsync(controller, tenant.Id, created.Id);

    Assert.Equal(InstallerKeyStatus.Exhausted, key.Status);
    Assert.False(key.CanRestore);
  }

  [Fact]
  public async Task GetAll_WhenARevokedKeyHasDevices_ReportsTheBlockedDeleteWithoutTheRevokeSuggestion()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Revoked With Devices Tenant",
      "revokedwithdevicesowner@test.local");
    var keyId = await CreateKeyAsync(controller, tenant.Id);

    var device = await services.CreateTestDevice(tenant.Id);
    await using (var db = scope.ServiceProvider.GetRequiredService<AppDb>())
    {
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
      storedDevice.AgentInstallerKeyId = keyId;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var revokeResult = await controller.Revoke(
      keyId,
      tenant.Id,
      new RevokeInstallerKeyRequestDto(InstallerKeyRevokedReason.Retired),
      TestContext.Current.CancellationToken);
    Assert.IsType<NoContentResult>(revokeResult);

    var key = await GetKeyAsync(controller, tenant.Id, keyId);

    Assert.False(key.CanDelete);
    Assert.Equal("Key is in use by 1 device and cannot be deleted.", key.DeleteBlockedReason);
  }

  [Fact]
  public async Task GetAll_WhenCallerAsksForAnotherTenant_Forbids()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controllerA, tenantA, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Tenant A",
      "a@test.local");
    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");

    var result = await controllerA.GetAll(tenantB.Id, TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result.Result);
  }

  [Fact]
  public async Task GetAll_WhenCallerHasOthersRead_ReturnsAllTenantKeys()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (controllerA, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "listallowner@test.local");
    await CreateKeyAsync(controllerA, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "listallother@test.local");
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);
    await CreateKeyAsync(controllerB, tenant.Id);

    await GrantTenantPermissions(services, tenant.Id, userB.Id, PermissionNames.InstallerKeyOthersRead);
    var controllerBWithGrant = await scope.CreateControllerWithUser<InstallerKeysController>(userB);

    var result = await controllerBWithGrant.GetAll(tenant.Id, TestContext.Current.CancellationToken);

    var response = Assert.IsType<InstallerKeysResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    Assert.Equal(2, response.Items.Count);
  }

  [Fact]
  public async Task GetAll_WhenCallerLacksOthersRead_OnlyReturnsOwnKeys()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (controllerA, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "owner@test.local");
    var ownKey = await CreateKeyAsync(controllerA, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "other@test.local");
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);
    await CreateKeyAsync(controllerB, tenant.Id);

    var result = await controllerA.GetAll(tenant.Id, TestContext.Current.CancellationToken);

    var response = Assert.IsType<InstallerKeysResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
    Assert.Single(response.Items);
    Assert.Equal(ownKey, response.Items[0].Id);
  }

  [Fact]
  public async Task GetAll_WhenKeyIsActive_ReportsActiveAndDeletable()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Active Tenant",
      "activeowner@test.local");
    var keyId = await CreateKeyAsync(controller, tenant.Id);

    var key = await GetKeyAsync(controller, tenant.Id, keyId);

    Assert.Equal(InstallerKeyStatus.Active, key.Status);
    Assert.True(key.CanDelete);
    Assert.Null(key.DeleteBlockedReason);
    Assert.False(key.CanRestore);
  }

  [Fact]
  public async Task GetAll_WhenKeyIsExpiredOnTheServerClock_ReportsExpired()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Expiring Tenant",
      "expiringowner@test.local");

    var created = Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(
      Assert.IsType<OkObjectResult>((await controller.Create(new CreateInstallerKeyRequestDto(
        tenant.Id,
        InstallerKeyType.TimeBased,
        Expiration: testApp.TimeProvider.GetUtcNow().AddHours(1)))).Result!).Value);

    Assert.Equal(InstallerKeyStatus.Active, (await GetKeyAsync(controller, tenant.Id, created.Id)).Status);

    testApp.TimeProvider.Advance(TimeSpan.FromHours(2));

    Assert.Equal(InstallerKeyStatus.Expired, (await GetKeyAsync(controller, tenant.Id, created.Id)).Status);
  }

  [Fact]
  public async Task GetAll_WhenRevocationCommandsAnUninstall_ReportsAutoUninstallsAndNoRestore()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Uninstall Tenant",
      "uninstallowner@test.local");

    var created = await CreateKeyWithPolicyAsync(
      controller,
      tenant.Id,
      revokeBlocksAuth: false,
      revokeAutoUninstalls: true,
      autoDelete: false);

    var revokeResult = await controller.Revoke(
      created.Id,
      tenant.Id,
      new RevokeInstallerKeyRequestDto(InstallerKeyRevokedReason.Retired),
      TestContext.Current.CancellationToken);
    Assert.IsType<NoContentResult>(revokeResult);

    var key = await GetKeyAsync(controller, tenant.Id, created.Id);

    Assert.Equal(InstallerKeyStatus.AutoUninstalls, key.Status);
    Assert.False(key.CanRestore);
  }

  [Fact]
  public async Task GetAll_WhenRevocationDoesNotCommandAnUninstall_ReportsRevokedAndRestore()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Revoked Tenant",
      "revokedowner@test.local");
    var keyId = await CreateKeyAsync(controller, tenant.Id);

    var revokeResult = await controller.Revoke(
      keyId,
      tenant.Id,
      new RevokeInstallerKeyRequestDto(InstallerKeyRevokedReason.Retired),
      TestContext.Current.CancellationToken);
    Assert.IsType<NoContentResult>(revokeResult);

    var key = await GetKeyAsync(controller, tenant.Id, keyId);

    Assert.Equal(InstallerKeyStatus.Revoked, key.Status);
    Assert.True(key.CanRestore);
  }

  [Fact]
  public async Task GetAll_WithServerPrincipal_ReturnsRequestedTenantKeys()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (creatorController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Key Tenant",
      "creator@test.local");
    var createResult = await creatorController.Create(new CreateInstallerKeyRequestDto(
      tenant.Id,
      InstallerKeyType.Persistent));
    var keyId = Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(
      Assert.IsType<OkObjectResult>(createResult.Result!).Value).Id;

    var serverController = await scope.CreateControllerWithServerPrincipal<InstallerKeysController>();
    var listResult = await serverController.GetAll(tenant.Id, TestContext.Current.CancellationToken);

    var response = Assert.IsType<InstallerKeysResponseDto>(Assert.IsType<OkObjectResult>(listResult.Result!).Value);
    Assert.Single(response.Items);
    Assert.Equal(keyId, response.Items[0].Id);
  }

  [Fact]
  public async Task GetUsages_WhenKeyWasCreatedByAnotherUser_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (ownerController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "usageowner@test.local");
    var keyId = await CreateKeyAsync(ownerController, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "usagereader@test.local");
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);

    var result = await controllerB.GetUsages(keyId, tenant.Id, cancellationToken: TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task GetUsages_WhenPageSizeIsOutOfRange_ClampsIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Clamp Tenant",
      "clampowner@test.local");
    var keyId = await CreateKeyAsync(controller, tenant.Id);

    var tooSmall = Assert.IsType<InstallerKeyUsagesResponseDto>(
      Assert.IsType<OkObjectResult>(await controller.GetUsages(keyId, tenant.Id, page: -5, pageSize: 0, cancellationToken: TestContext.Current.CancellationToken)).Value);
    Assert.Equal(1, tooSmall.PageSize);
    Assert.Equal(0, tooSmall.Page);

    var tooLarge = Assert.IsType<InstallerKeyUsagesResponseDto>(
      Assert.IsType<OkObjectResult>(await controller.GetUsages(keyId, tenant.Id, page: 0, pageSize: 10_000, cancellationToken: TestContext.Current.CancellationToken)).Value);
    Assert.Equal(200, tooLarge.PageSize);
  }

  [Fact]
  public async Task GetUsages_WhenSearching_PassesTheSearchThrough()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (controller, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Search Tenant",
      "searchowner@test.local");
    var keyId = await CreateKeyAsync(controller, tenant.Id);

    var device = await services.CreateTestDevice(tenant.Id);
    var keyManager = services.GetRequiredService<IAgentInstallerKeyManager>();
    var key = await keyManager.TryGetKey(keyId, tenant.Id);
    Assert.True(key.IsSuccess, key.Reason);

    await InstallerKeyTestEnrollment.ConsumeTestUse(services, keyManager, keyId, device.Id);

    var result = Assert.IsType<InstallerKeyUsagesResponseDto>(
      Assert.IsType<OkObjectResult>(await controller.GetUsages(keyId, tenant.Id, search: "no-such-device-name", cancellationToken: TestContext.Current.CancellationToken)).Value);

    Assert.Empty(result.Items);
    Assert.Equal(0, result.TotalItems);
  }

  [Fact]
  public async Task Rename_WhenKeyWasCreatedByAnotherUser_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var services = scope.ServiceProvider;

    var (ownerController, tenant, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Shared Tenant",
      "renameowner@test.local");
    var keyId = await CreateKeyAsync(ownerController, tenant.Id);

    var userB = await services.CreateTestUser(tenant.Id, "renamer@test.local");
    var controllerB = await scope.CreateControllerWithUser<InstallerKeysController>(userB);

    var result = await controllerB.Rename(
      keyId,
      tenant.Id,
      new RenameInstallerKeyRequestDto("stolen name"),
      TestContext.Current.CancellationToken);

    Assert.IsType<NotFoundResult>(result);
  }

  [Fact]
  public async Task Revoke_WhenCallerAsksForAnotherTenant_Forbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controllerA, _, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Tenant A",
      "a@test.local");
    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");

    var result = await controllerA.Revoke(
      Guid.NewGuid(),
      tenantB.Id,
      new RevokeInstallerKeyRequestDto(InstallerKeyRevokedReason.Retired),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result);
  }

  [Fact]
  public async Task Unrevoke_WhenCallerAsksForAnotherTenant_Forbidden()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();

    var (controllerA, _, _) = await scope.CreateControllerWithTestData<InstallerKeysController>(
      "Tenant A",
      "a@test.local");
    var tenantB = await scope.ServiceProvider.CreateTestTenant("Tenant B");

    var result = await controllerA.Unrevoke(Guid.NewGuid(), tenantB.Id, TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result);
  }

  private static async Task<Guid> CreateKeyAsync(InstallerKeysController controller, Guid tenantId)
  {
    var result = await controller.Create(new CreateInstallerKeyRequestDto(
      tenantId,
      InstallerKeyType.Persistent));

    return Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(
      Assert.IsType<OkObjectResult>(result.Result!).Value).Id;
  }

  private static async Task<V1Dtos.CreateInstallerKeyResponseDto> CreateKeyWithPolicyAsync(
    InstallerKeysController controller,
    Guid tenantId,
    bool revokeBlocksAuth,
    bool revokeAutoUninstalls,
    bool autoDelete)
  {
    var result = await controller.Create(new CreateInstallerKeyRequestDto(tenantId, InstallerKeyType.Persistent)
    {
      RevokeBlocksAuth = revokeBlocksAuth,
      RevokeAutoUninstalls = revokeAutoUninstalls,
      AutoDelete = autoDelete
    });

    return Assert.IsType<V1Dtos.CreateInstallerKeyResponseDto>(Assert.IsType<OkObjectResult>(result.Result!).Value);
  }

  private static async Task<InstallerKeyDto> GetKeyAsync(InstallerKeysController controller, Guid tenantId, Guid keyId)
  {
    var listResult = await controller.GetAll(tenantId, TestContext.Current.CancellationToken);
    var items = Assert.IsType<InstallerKeysResponseDto>(Assert.IsType<OkObjectResult>(listResult.Result!).Value).Items;

    return Assert.Single(items, x => x.Id == keyId);
  }

  private static async Task GrantTenantPermissions(
    IServiceProvider services,
    Guid tenantId,
    Guid userId,
    params string[] permissionNames)
  {
    using var grantScope = services.CreateScope();
    await using var db = grantScope.ServiceProvider.GetRequiredService<AppDb>();

    foreach (var permissionName in permissionNames)
    {
      db.PermissionAssignments.Add(PermissionAssignment.CreateGrant(
        PermissionPrincipalKind.User,
        userId,
        permissionName,
        PermissionScopeKind.Tenant,
        tenantId,
        tenantId,
        createdBy: null));
    }

    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }
}
