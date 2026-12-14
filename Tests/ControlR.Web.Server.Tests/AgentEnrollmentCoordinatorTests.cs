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
  public async Task Enroll_WhenRerunAfterExpiry_SucceedsWithoutConsuming()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"rerun-expired-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var timeProvider = testApp.TimeProvider;

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: timeProvider.GetUtcNow().AddHours(1),
      friendlyName: "Rerun Expired Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    var first = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
    Assert.True(first.IsSuccess, first.Reason);

    timeProvider.Advance(TimeSpan.FromHours(2));

    var rerun = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
    Assert.True(rerun.IsSuccess, rerun.Reason);

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys.SingleAsync(x => x.Id == installerKey.Id, TestContext.Current.CancellationToken);
    Assert.Equal(1, key.UsedCount);
  }

  [Fact]
  public async Task Enroll_WhenRerunWithRevokedKey_Refuses()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"rerun-revoked-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 5,
      expiration: null,
      friendlyName: "Rerun Revoked Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var first = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
      Assert.True(first.IsSuccess, first.Reason);
    }

    var revoke = await keyManager.RevokeKey(
      installerKey.Id,
      InstallerKeyRevokedReason.Retired,
      TestActors.UserPrincipal(user.Id, tenant.Id),
      tenant.Id,
      TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    // A fresh scope, as each enrollment request gets, so the key is read after the revoke.
    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var rerun = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
      Assert.False(rerun.IsSuccess);
      Assert.Equal(HttpResultErrorCode.Forbidden, rerun.ErrorCode);
    }
  }

  [Fact]
  public async Task Enroll_WhenRerunWithWrongSecret_Refuses()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"rerun-secret-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 5,
      expiration: null,
      friendlyName: "Rerun Secret Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using var scope = testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();

    var first = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
    Assert.True(first.IsSuccess, first.Reason);

    // Holding the seat already does not excuse a wrong secret.
    var rerun = await Enroll(coordinator, installerKey.Id, "not-the-secret", deviceDto);
    Assert.False(rerun.IsSuccess);
  }

  [Fact]
  public async Task Enroll_WhenTheDeviceAlreadyUsesTheKey_DoesNotConsumeAgain()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"reenroll-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 5,
      expiration: null,
      friendlyName: "Re-enroll Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var first = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
      Assert.True(first.IsSuccess, first.Reason);
    }

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var second = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
      Assert.True(second.IsSuccess, second.Reason);
    }

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    var key = await db.AgentInstallerKeys.SingleAsync(x => x.Id == installerKey.Id, TestContext.Current.CancellationToken);
    Assert.Equal(1, key.UsedCount);

    // Both presentations are recorded. Only the allowance ignores the second one.
    Assert.Equal(
      2,
      await db.AgentInstallerKeyUsages.CountAsync(x => x.AgentInstallerKeyId == installerKey.Id, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Enroll_WhenTheDeviceSwitchesKeys_ConsumesTheNewKey()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"rekey-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var firstKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "First Key");

    var secondKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Second Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var first = await Enroll(coordinator, firstKey.Id, firstKey.KeySecret, deviceDto);
      Assert.True(first.IsSuccess, first.Reason);
    }

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var second = await Enroll(coordinator, secondKey.Id, secondKey.KeySecret, deviceDto);
      Assert.True(second.IsSuccess, second.Reason);
    }

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    var newKey = await db.AgentInstallerKeys.SingleAsync(x => x.Id == secondKey.Id, TestContext.Current.CancellationToken);
    Assert.Equal(1, newKey.UsedCount);

    var device = await db.Devices.IgnoreQueryFilters().SingleAsync(x => x.Id == deviceDto.Id, TestContext.Current.CancellationToken);
    Assert.Equal(secondKey.Id, device.AgentInstallerKeyId);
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
  public async Task Enroll_WhenTheKeyIsSpentAndTheInstallerIsRerun_Succeeds()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"spent-rerun-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var installerKey = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Spent Rerun Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var first = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
      Assert.True(first.IsSuccess, first.Reason);
    }

    // Re-running the installer on this machine presents the same device id, which it reads from its
    // settings file. The machine holds its seat already, so the spent key does not refuse it.
    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var rerun = await Enroll(coordinator, installerKey.Id, installerKey.KeySecret, deviceDto);
      Assert.True(rerun.IsSuccess, rerun.Reason);
    }

    await using var assertScope = testApp.Services.CreateAsyncScope();
    await using var db = assertScope.ServiceProvider.GetRequiredService<AppDb>();

    var key = await db.AgentInstallerKeys.SingleAsync(x => x.Id == installerKey.Id, TestContext.Current.CancellationToken);
    Assert.Equal(1, key.UsedCount);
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

    public Task<HttpResult<InternalDtos.AgentInstallerKeyUsagesDto>> GetKeyUsages(Guid keyId, ClaimsPrincipal user, Guid tenantId, int page = 0, int pageSize = 50, string? search = null, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task RecordReenroll(AppDb db, AgentInstallerKey key, Guid deviceId, string? deviceName, string? deviceAlias, string? remoteIpAddress, CancellationToken cancellationToken) =>
      inner.RecordReenroll(db, key, deviceId, deviceName, deviceAlias, remoteIpAddress, cancellationToken);

    public Task<HttpResult> RenameKey(Guid keyId, string friendlyName, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult> RevokeKey(Guid keyId, InstallerKeyRevokedReason reason, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> TryGetKey(Guid keyId, Guid tenantId) =>
      throw new NotSupportedException();

    public Task<HttpResult> UnrevokeKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> ValidateKey(Guid keyId, string keySecret, Guid deviceId = default) =>
      throw new NotSupportedException();

    public Task<HttpResult<AgentInstallerKey>> ValidateKey(AppDb db, Guid keyId, string keySecret, Guid deviceId, CancellationToken cancellationToken) =>
      inner.ValidateKey(db, keyId, keySecret, deviceId, cancellationToken);
  }
}
