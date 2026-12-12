using ControlR.Web.Server.Data;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.ServiceAccounts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class ServiceAccountCredentialPurgeTests(ITestOutputHelper testOutput)
{
  [Fact]
  public async Task PurgeCredentialForServer_RemovesRevokedCredentialAndLogsDeletion()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput);
    using var scope = testApp.CreateScope();
    var manager = scope.ServiceProvider.GetRequiredService<IServiceAccountManager>();

    var createResult = await manager.CreateForServer(
      "Purge Server SA", null, ServiceAccountAccessMode.Unrestricted, TestContext.Current.CancellationToken);
    Assert.True(createResult.IsSuccess, createResult.Reason);
    var accountId = createResult.Value.Id;

    var credResult = await manager.AddCredentialForServer(
      accountId, "Doomed", null, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(credResult.IsSuccess, credResult.Reason);
    var credentialId = credResult.Value.Credential.Id;

    var revokeResult = await manager.RevokeCredentialForServer(
      accountId, credentialId, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(revokeResult.IsSuccess, revokeResult.Reason);

    var purgeResult = await manager.PurgeCredentialForServer(
      accountId, credentialId, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(purgeResult.IsSuccess, purgeResult.Reason);

    using var verifyScope = testApp.CreateScope();
    await using var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var stillExists = await db.ServiceAccountCredentials
      .IgnoreQueryFilters()
      .AnyAsync(x => x.Id == credentialId, TestContext.Current.CancellationToken);
    Assert.False(stillExists);

    var log = await db.AuthorizationChangeLogs
      .IgnoreQueryFilters()
      .SingleAsync(
        x => x.ActionType == AuthorizationChangeLogActions.ServiceAccountCredentialDeleted &&
             x.TargetId == credentialId,
        TestContext.Current.CancellationToken);
    Assert.Equal(AuthorizationChangeLogTargetTypes.ServiceAccountCredential, log.TargetType);
  }

  [Fact]
  public async Task PurgeCredentialForServer_WhenCredentialActive_ReturnsBadRequest()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput);
    using var scope = testApp.CreateScope();
    var manager = scope.ServiceProvider.GetRequiredService<IServiceAccountManager>();

    var createResult = await manager.CreateForServer(
      "Active Cred SA", null, ServiceAccountAccessMode.Unrestricted, TestContext.Current.CancellationToken);
    Assert.True(createResult.IsSuccess, createResult.Reason);

    var credResult = await manager.AddCredentialForServer(
      createResult.Value.Id, "Live", null, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(credResult.IsSuccess, credResult.Reason);

    var purgeResult = await manager.PurgeCredentialForServer(
      createResult.Value.Id, credResult.Value.Credential.Id, TestActors.User(), TestContext.Current.CancellationToken);

    Assert.False(purgeResult.IsSuccess);
    Assert.Equal(HttpResultErrorCode.BadRequest, purgeResult.ErrorCode);
  }

  [Fact]
  public async Task PurgeCredentialForServer_WhenCredentialExpired_RemovesIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput);
    using var scope = testApp.CreateScope();
    var manager = scope.ServiceProvider.GetRequiredService<IServiceAccountManager>();

    var createResult = await manager.CreateForServer(
      "Expired Cred SA", null, ServiceAccountAccessMode.Unrestricted, TestContext.Current.CancellationToken);
    Assert.True(createResult.IsSuccess, createResult.Reason);

    var credResult = await manager.AddCredentialForServer(
      createResult.Value.Id,
      "Expiring soon",
      testApp.TimeProvider.GetUtcNow().AddMinutes(5),
      TestActors.User(),
      TestContext.Current.CancellationToken);
    Assert.True(credResult.IsSuccess, credResult.Reason);

    testApp.TimeProvider.Advance(TimeSpan.FromMinutes(10));

    var purgeResult = await manager.PurgeCredentialForServer(
      createResult.Value.Id, credResult.Value.Credential.Id, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(purgeResult.IsSuccess, purgeResult.Reason);
  }

  [Fact]
  public async Task PurgeCredentialForTenant_RemovesRevokedCredentialWithTenantAudit()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();

    using var scope = testApp.CreateScope();
    var manager = scope.ServiceProvider.GetRequiredService<IServiceAccountManager>();

    var createResult = await manager.CreateForTenant(
      "Tenant Purge Ok SA", null, tenant.Id, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(createResult.IsSuccess, createResult.Reason);

    var credResult = await manager.AddCredentialForTenant(
      createResult.Value.Id, tenant.Id, "Doomed", null, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(credResult.IsSuccess, credResult.Reason);

    await manager.RevokeCredentialForTenant(
      createResult.Value.Id, credResult.Value.Credential.Id, tenant.Id, TestActors.User(), TestContext.Current.CancellationToken);

    var purgeResult = await manager.PurgeCredentialForTenant(
      createResult.Value.Id, credResult.Value.Credential.Id, tenant.Id, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(purgeResult.IsSuccess, purgeResult.Reason);

    using var verifyScope = testApp.CreateScope();
    await using var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var log = await db.AuthorizationChangeLogs
      .IgnoreQueryFilters()
      .SingleAsync(
        x => x.ActionType == AuthorizationChangeLogActions.ServiceAccountCredentialDeleted &&
             x.TargetId == credResult.Value.Credential.Id,
        TestContext.Current.CancellationToken);
    Assert.Equal(tenant.Id, log.OwningTenantId);
  }

  [Fact]
  public async Task PurgeCredentialForTenant_WrongTenant_ReturnsNotFound()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput);
    var tenant = await testApp.App.Services.CreateTestTenant();
    var otherTenant = await testApp.App.Services.CreateTestTenant();

    using var scope = testApp.CreateScope();
    var manager = scope.ServiceProvider.GetRequiredService<IServiceAccountManager>();

    var createResult = await manager.CreateForTenant(
      "Tenant Purge SA", null, tenant.Id, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(createResult.IsSuccess, createResult.Reason);

    var credResult = await manager.AddCredentialForTenant(
      createResult.Value.Id, tenant.Id, "Doomed", null, TestActors.User(), TestContext.Current.CancellationToken);
    Assert.True(credResult.IsSuccess, credResult.Reason);

    await manager.RevokeCredentialForTenant(
      createResult.Value.Id, credResult.Value.Credential.Id, tenant.Id, TestActors.User(), TestContext.Current.CancellationToken);

    var purgeResult = await manager.PurgeCredentialForTenant(
      createResult.Value.Id,
      credResult.Value.Credential.Id,
      otherTenant.Id,
      TestActors.User(),
      TestContext.Current.CancellationToken);

    Assert.False(purgeResult.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, purgeResult.ErrorCode);

    using var verifyScope = testApp.CreateScope();
    await using var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var stillExists = await db.ServiceAccountCredentials
      .IgnoreQueryFilters()
      .AnyAsync(x => x.Id == credResult.Value.Credential.Id, TestContext.Current.CancellationToken);
    Assert.True(stillExists);
  }
}
