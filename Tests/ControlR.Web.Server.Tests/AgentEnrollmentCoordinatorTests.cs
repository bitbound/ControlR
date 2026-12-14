using System.Net;
using System.Security.Claims;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControlR.Web.Server.Tests;

public class AgentEnrollmentCoordinatorTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Enroll_WhenConsumeKeyFailsAfterTheDeviceSave_RollsBackTheDeviceRow()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-consume-fail-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Consume Failure Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = new AgentEnrollmentCoordinator(
      testApp.Services.GetRequiredService<IAsyncLock>(),
      scope.ServiceProvider.GetRequiredService<IAppDbSession>(),
      new FailingConsumeKeyManager(keyManager),
      scope.ServiceProvider.GetRequiredService<IDeviceManager>(),
      testApp.TimeProvider,
      testApp.Services.GetRequiredService<ILogger<AgentEnrollmentCoordinator>>());

    var result = await coordinator.Enroll(
      installerKey.Id,
      installerKey.KeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: null,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(FailingConsumeKeyManager.RefusalReason, result.Reason);

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    Assert.Empty(await db.Devices.IgnoreQueryFilters().Where(x => x.Id == deviceDto.Id).ToListAsync(TestContext.Current.CancellationToken));
    Assert.Empty(await db.AgentInstallerKeyUsages.Where(x => x.AgentInstallerKeyId == installerKey.Id).ToListAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Enroll_WhenTheDeviceWriteFails_WritesNothing()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var otherTenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-rollback-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Rollback Key");

    // The customer belongs to another tenant, so the device write refuses before anything is saved.
    var otherCustomerId = await CreateCustomer(testApp, otherTenant.Id);
    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.Enroll(
      installerKey.Id,
      installerKey.KeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: otherCustomerId,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken));

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    Assert.Empty(await db.AgentInstallerKeyUsages.Where(x => x.AgentInstallerKeyId == installerKey.Id).ToListAsync(TestContext.Current.CancellationToken));
    Assert.Empty(await db.Devices.IgnoreQueryFilters().Where(x => x.Id == deviceDto.Id).ToListAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Enroll_WhenTheKeyIsValid_CommitsTheUsageAndDeviceRows()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-commit-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Commit Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    var result = await coordinator.Enroll(
      installerKey.Id,
      installerKey.KeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: null,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    var usage = await db.AgentInstallerKeyUsages.SingleAsync(
      x => x.AgentInstallerKeyId == installerKey.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(deviceDto.Id, usage.DeviceId);
    Assert.Equal("10.0.0.5", usage.RemoteIpAddress);

    var device = await db.Devices.IgnoreQueryFilters().SingleAsync(
      x => x.Id == deviceDto.Id,
      TestContext.Current.CancellationToken);
    Assert.Equal(installerKey.Id, device.AgentInstallerKeyId);
  }

  [Fact]
  public async Task Enroll_WhenTheLastAllowedUseIsTakenTwice_ConsumesItOnce()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"enroll-race-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Last Use Key");

    // Two scopes give each enrollment its own context and transaction, so this is two requests
    // serialized by the shared per-key lock, not one context used twice.
    using var firstScope = testApp.CreateScope();
    using var secondScope = testApp.CreateScope();
    var firstCoordinator = firstScope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
    var secondCoordinator = secondScope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    var results = await Task.WhenAll(
      Enroll(firstCoordinator, installerKey.Id, installerKey.KeySecret, TestDeviceDtos.Create(tenant.Id)),
      Enroll(secondCoordinator, installerKey.Id, installerKey.KeySecret, TestDeviceDtos.Create(tenant.Id)));

    Assert.Equal(1, results.Count(x => x.IsSuccess));

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    Assert.Equal(
      1,
      await db.AgentInstallerKeyUsages.CountAsync(
        x => x.AgentInstallerKeyId == installerKey.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(
      1,
      await db.Devices.IgnoreQueryFilters().CountAsync(
        x => x.AgentInstallerKeyId == installerKey.Id,
        TestContext.Current.CancellationToken));
  }

  private static async Task<Guid> CreateCustomer(TestApp testApp, Guid tenantId)
  {
    using var scope = testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var customer = new Customer { TenantId = tenantId, Name = $"Customer {Guid.NewGuid():N}" };
    db.Customers.Add(customer);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    return customer.Id;
  }

  private static Task<Primitives.HttpResult<Device>> Enroll(
    IAgentEnrollmentCoordinator coordinator,
    Guid installerKeyId,
    string installerKeySecret,
    DeviceUpdateRequestDto deviceDto) =>
    coordinator.Enroll(
      installerKeyId,
      installerKeySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: null,
      remoteIpAddress: IPAddress.Parse("10.0.0.5"),
      TestContext.Current.CancellationToken);

  private sealed class FailingConsumeKeyManager(IAgentInstallerKeyManager inner) : IAgentInstallerKeyManager
  {
    public const string RefusalReason = "ConsumeKey refused by the test stub.";

    public Task<HttpResult> ConsumeKey(
      AppDb db,
      AgentInstallerKey key,
      Guid deviceId,
      string? deviceName,
      string? deviceAlias,
      string? remoteIpAddress,
      CancellationToken cancellationToken) =>
      Task.FromResult(HttpResult.Fail(HttpResultErrorCode.BadRequest, RefusalReason));

    public Task<InternalDtos.CreateInstallerKeyResponseDto> CreateKey(
      Guid tenantId,
      Guid creatorId,
      InstallerKeyCreatorKind creatorKind,
      uint? allowedUses,
      DateTimeOffset? expiration,
      string? friendlyName,
      bool revokeBlocksAuth = false,
      bool revokeAutoUninstalls = false,
      bool autoDelete = false) =>
      throw new NotSupportedException();

    public Task<HttpResult> DeleteKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>> GetAllKeys(Guid tenantId, ClaimsPrincipal user, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<InternalDtos.AgentInstallerKeyUsagesDto>> GetKeyUsages(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult> RenameKey(Guid keyId, string friendlyName, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult> RevokeKey(Guid keyId, InstallerKeyRevokedReason reason, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> TryGetKey(Guid keyId, Guid tenantId) =>
      throw new NotSupportedException();

    public Task<HttpResult> UnrevokeKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> ValidateAndConsumeKey(Guid keyId, string keySecret, Guid deviceId, string? remoteIpAddress = null, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> ValidateKey(Guid keyId, string keySecret) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> ValidateKey(AppDb db, Guid keyId, string keySecret, CancellationToken cancellationToken) =>
      inner.ValidateKey(db, keyId, keySecret, cancellationToken);
  }
}
