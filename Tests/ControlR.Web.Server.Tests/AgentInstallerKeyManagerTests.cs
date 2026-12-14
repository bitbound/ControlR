using System.Security.Claims;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.Web.Server.Tests;

public class AgentInstallerKeyManagerTests(ITestOutputHelper testOutput) : IAsyncLifetime
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  private ClaimsPrincipal _creator = null!;
  private Guid _creatorId;
  private AgentInstallerKeyManager _keyManager = null!;
  private Guid _tenantId;
  private TestApp _testApp = null!;
  private FakeTimeProvider _timeProvider = null!;

  [Fact]
  public void AgentInstallerKeyHistoryDays_DefaultValue_Is90()
  {
    var options = new AppOptions();
    Assert.Equal(90, options.AgentInstallerKeyHistoryDays);
  }

  [Fact]
  public async Task ConsumeKey_RecordsRemoteIpAddress()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Test Key");

    var remoteIp = "192.168.1.100";
    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id, remoteIpAddress: remoteIp);

    using var scope = _testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var usage = await db.AgentInstallerKeyUsages.SingleAsync(x => x.AgentInstallerKeyId == dto.Id, TestContext.Current.CancellationToken);
    Assert.Equal(remoteIp, usage.RemoteIpAddress);
  }

  [Fact]
  public async Task ConsumeKey_WhenAllowedUsesAreSpent_RefusesWithoutAddingAUsage()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Spent Consume Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);

    // The per-key lock serializes enrollments, so the counter claim inside ConsumeKey is only
    // reachable by calling it directly on a key that is already spent.
    using var scope = _testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys.SingleAsync(x => x.Id == dto.Id, TestContext.Current.CancellationToken);

    var result = await _keyManager.ConsumeKey(db, key, Guid.NewGuid(), null, null, null, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.BadRequest, result.ErrorCode);
    Assert.Equal("Key has no allowed installs remaining", result.Reason);
    Assert.Equal(
      1,
      await db.AgentInstallerKeyUsages.CountAsync(x => x.AgentInstallerKeyId == dto.Id, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateKey_WhenBothLimitsGiven_KeepsBothAndReportsLimited()
  {
    var expiration = _timeProvider.GetUtcNow() + TimeSpan.FromDays(7);
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 3,
        expiration: expiration,
        friendlyName: "Both Limits");

    var stored = (await _keyManager.TryGetKey(dto.Id, _tenantId)).Value!;

    Assert.Equal(InstallerKeyType.Limited, stored.KeyType);
    Assert.Equal(3u, stored.AllowedUses);
    Assert.Equal(expiration, stored.Expiration);
  }

  [Fact]
  public async Task CreateKey_WhenNoLimitsGiven_ReportsPersistentType()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "No Limits");

    var stored = (await _keyManager.TryGetKey(dto.Id, _tenantId)).Value!;

    Assert.Equal(InstallerKeyType.Persistent, stored.KeyType);
    Assert.Null(stored.Expiration);
    Assert.Null(stored.AllowedUses);
  }

  [Fact]
  public async Task CreateKey_WhenOnlyUsesGiven_LeavesExpirationNull()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 5,
        expiration: null,
        friendlyName: "Test Key");

    Assert.Null(dto.Expiration);
    Assert.Equal(InstallerKeyType.Limited, dto.KeyType);
  }

  [Fact]
  public async Task CreateKey_WithRevocationPolicy_ReturnsAndStoresFlags()
  {
    var created = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Policy Key",
        revokeBlocksAuth: true,
        revokeAutoUninstalls: false,
        autoDelete: true);

    Assert.True(created.RevokeBlocksAuth);
    Assert.False(created.RevokeAutoUninstalls);
    Assert.True(created.AutoDelete);

    var keys = await GetAllKeysAsync(_creator);
    var key = Assert.Single(keys);
    Assert.True(key.RevokeBlocksAuth);
    Assert.False(key.RevokeAutoUninstalls);
    Assert.True(key.AutoDelete);
    Assert.Null(key.RevokedAt);
    Assert.Null(key.RevokedReason);
  }

  [Fact]
  public async Task DeleteKey_ByCallerWithOthersWrite_Succeeds()
  {
    await _testApp.Services.GrantTenantPermissions(_tenantId, _creatorId, PermissionNames.InstallerKeyOthersWrite);

    var otherUser = await _testApp.Services.CreateTestUser(_tenantId, email: $"other-{Guid.NewGuid():N}@test.local");

    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var result = await _keyManager.DeleteKey(dto.Id, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.False(keyResult.IsSuccess);
  }

  [Fact]
  public async Task DeleteKey_ByKeyCreator_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var result = await _keyManager.DeleteKey(dto.Id, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.False(keyResult.IsSuccess);
  }

  [Fact]
  public async Task DeleteKey_ByNonCreatorWithoutOthersWrite_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var otherUserId = Guid.NewGuid();
    var result = await _keyManager.DeleteKey(dto.Id, TestActors.UserPrincipal(otherUserId, _tenantId), _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(keyResult.IsSuccess);
  }

  [Fact]
  public async Task DeleteKey_CrossTenant_Fails()
  {
    var otherTenant = await _testApp.Services.CreateTestTenant();
    var otherUser = await _testApp.Services.CreateTestUser(otherTenant.Id, email: $"cross-{Guid.NewGuid():N}@test.local");

    var dto = await _keyManager.CreateKey(
        tenantId: otherTenant.Id,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Tenant Key");

    var result = await _keyManager.DeleteKey(dto.Id, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task DeleteKey_KeepsItsUsageRowsAsAuditHistory()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"audit-delete-{Guid.NewGuid():N}@test.local");

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Audit Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var enrolled = await coordinator.Enroll(
        dto.Id,
        dto.KeySecret,
        deviceDto,
        tagIds: null,
        publicKeyBase64: null,
        customerId: null,
        remoteIpAddress: null,
        TestContext.Current.CancellationToken);
      Assert.True(enrolled.IsSuccess, enrolled.Reason);
    }

    using (var scope = testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == deviceDto.Id, TestContext.Current.CancellationToken);
      db.Devices.Remove(storedDevice);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var result = await keyManager.DeleteKey(
      dto.Id,
      TestActors.UserPrincipal(user.Id, tenant.Id),
      tenant.Id,
      TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);

    using (var scope = testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var usage = await db.AgentInstallerKeyUsages.SingleAsync(
        x => x.DeviceId == deviceDto.Id,
        TestContext.Current.CancellationToken);

      Assert.Null(usage.AgentInstallerKeyId);
      Assert.Equal(deviceDto.Name, usage.DeviceName);
    }
  }

  [Fact]
  public async Task DeleteKey_KeyNotFound_Fails()
  {
    var result = await _keyManager.DeleteKey(Guid.NewGuid(), _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task DeleteKey_WhenCallerIsNotAuthenticated_ReturnsUnauthorized()
  {
    var dto = await CreateRevokeSubject("Anonymous Key");

    var result = await _keyManager.DeleteKey(dto.Id, new ClaimsPrincipal(), _tenantId, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Unauthorized, result.ErrorCode);
  }

  [Fact]
  public async Task DeleteKey_WhenDeviceReferencesKey_ReturnsConflict()
  {
    var dto = await CreateRevokeSubject("Linked Key");
    var device = await _testApp.Services.CreateTestDevice(_tenantId);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var storedDevice = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
    storedDevice.AgentInstallerKeyId = dto.Id;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    var result = await _keyManager.DeleteKey(dto.Id, _creator, _tenantId, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Conflict, result.ErrorCode);
    Assert.Contains("1 device", result.Reason);
    Assert.True((await _keyManager.TryGetKey(dto.Id, _tenantId)).IsSuccess);
  }

  [Fact]
  public async Task DeleteKey_WhenTheDatabaseRefusesTheDelete_ReturnsConflict()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var tenant = await testApp.Services.CreateTestTenant();
    var otherTenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"fk-delete-{Guid.NewGuid():N}@test.local");

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Foreign Key Holder");

    // A device in another tenant still holds the foreign key, which is the state a delete that lost
    // the race to an enrollment is left in: the reference count misses it and the database refuses.
    var otherDevice = await testApp.Services.CreateTestDevice(otherTenant.Id);

    using (var scope = testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == otherDevice.Id, TestContext.Current.CancellationToken);
      storedDevice.AgentInstallerKeyId = dto.Id;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var result = await keyManager.DeleteKey(
      dto.Id,
      TestActors.UserPrincipal(user.Id, tenant.Id),
      tenant.Id,
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Conflict, result.ErrorCode);
    Assert.Contains("1 device", result.Reason);
    Assert.True((await keyManager.TryGetKey(dto.Id, tenant.Id)).IsSuccess);
  }

  [Fact]
  public async Task DeleteKey_WhenTheDeviceWasDeleted_SucceedsRightAway()
  {
    var dto = await CreateRevokeSubject("Device Removed Key");
    var device = await _testApp.Services.CreateTestDevice(_tenantId);

    using (var scope = _testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
      storedDevice.AgentInstallerKeyId = dto.Id;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id, device.Id);

    using (var scope = _testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
      db.Devices.Remove(storedDevice);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // The usage row outlives its device, and that alone no longer looks like an enrollment in flight.
    var result = await _keyManager.DeleteKey(dto.Id, _creator, _tenantId, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
    Assert.False((await _keyManager.TryGetKey(dto.Id, _tenantId)).IsSuccess);
  }

  public async ValueTask DisposeAsync()
  {
    await _testApp.DisposeAsync();
  }

  [Fact]
  public async Task Enroll_WhenConcurrent_DoesNotExceedAllowedUses()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Concurrent Key");

    const int attempts = 8;
    var tasks = Enumerable.Range(0, attempts).Select(_ =>
      InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret));

    var results = await Task.WhenAll(tasks);

    Assert.Equal(1, results.Count(r => r.IsSuccess));
  }

  [Fact]
  public async Task Enroll_WhenExpirationPassed_RejectsRequest()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: _timeProvider.GetLocalNow().AddHours(1),
        friendlyName: "Test Key");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var result = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.BadRequest, result.ErrorCode);
    Assert.Contains("expired", result.Reason, StringComparison.OrdinalIgnoreCase);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
  }

  [Fact]
  public async Task Enroll_WhenKeyRevoked_DoesNotConsumeUsage()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Revoked Consume Key");

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);

    var usages = await _keyManager.GetKeyUsages(dto.Id, _creator, _tenantId, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(usages.IsSuccess);
    Assert.Empty(usages.Value.Items);
  }

  [Fact]
  public async Task Enroll_WhenOnlyUsesSet_IgnoresTheClock()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Uses Only");

    _timeProvider.Advance(TimeSpan.FromDays(365));

    var consumed = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);
    Assert.True(consumed.IsSuccess, consumed.Reason);

    var exhausted = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);

    Assert.False(exhausted.IsSuccess);
    Assert.Equal("Key has no allowed installs remaining", exhausted.Reason);
  }

  [Fact]
  public async Task Enroll_WhenTokenIsCancelled_DoesNotConsumeUsage()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Cancelled Key");

    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    using var scope = _testApp.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
    var deviceDto = TestDeviceDtos.Create(_tenantId);

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      coordinator.Enroll(dto.Id, dto.KeySecret, deviceDto, tagIds: null, publicKeyBase64: null, customerId: null, remoteIpAddress: null, cts.Token));

    var usages = await _keyManager.GetKeyUsages(dto.Id, _creator, _tenantId, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(usages.IsSuccess);
    Assert.Empty(usages.Value.Items);
  }

  [Theory]
  [InlineData(1)]
  [InlineData(5)]
  [InlineData(10)]
  public async Task Enroll_WhenUsesAreUsedUp_Fails(uint allowedUses)
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: allowedUses,
      expiration: null,
      friendlyName: null);

    for (var i = 0; i < allowedUses; i++)
    {
      var validateResult = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);
      Assert.True(validateResult.IsSuccess, validateResult.Reason);
    }

    var finalValidateResult = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);
    Assert.False(finalValidateResult.IsSuccess);
  }

  [Fact]
  public async Task Enroll_WhenUsesRemain_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: null);

    var validateResult = await InstallerKeyTestEnrollment.EnrollTestDevice(_testApp.Services, _tenantId, dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess, validateResult.Reason);
  }

  [Fact]
  public async Task GetAllKeys_ByCallerWithOthersRead_ReturnsAllTenantKeys()
  {
    await _testApp.Services.GrantTenantPermissions(_tenantId, _creatorId, PermissionNames.InstallerKeyOthersRead);

    var otherUser = await _testApp.Services.CreateTestUser(_tenantId, email: $"other-{Guid.NewGuid():N}@test.local");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "My Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Key");

    var keys = await GetAllKeysAsync(_creator);
    Assert.Equal(2, keys.Count);
  }

  [Fact]
  public async Task GetAllKeys_KeepsExpiredKeysListed()
  {
    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Valid Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: _timeProvider.GetLocalNow().AddHours(1),
        friendlyName: "Expiring Key");

    var keys = await GetAllKeysAsync(_creator);
    Assert.Equal(2, keys.Count);

    _timeProvider.Advance(TimeSpan.FromHours(2));

    keys = await GetAllKeysAsync(_creator);
    Assert.Equal(2, keys.Count);
    Assert.Contains("Valid Key", keys.Select(x => x.FriendlyName));
    Assert.Contains("Expiring Key", keys.Select(x => x.FriendlyName));
  }

  [Fact]
  public async Task GetAllKeys_ReportsLimitedForALimitAndPersistentWithoutOne()
  {
    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: _timeProvider.GetUtcNow().AddHours(1),
        friendlyName: "Expiring Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Valid Key");

    var keys = await GetAllKeysAsync(_creator);

    Assert.Equal(InstallerKeyType.Limited, Assert.Single(keys, x => x.FriendlyName == "Expiring Key").KeyType);
    Assert.Equal(InstallerKeyType.Persistent, Assert.Single(keys, x => x.FriendlyName == "Valid Key").KeyType);
  }

  [Fact]
  public async Task GetAllKeys_UsageCountIsTheDurableInstallCount()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:AgentInstallerKeyHistoryDays", "1" }
      });

    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var timeProvider = testApp.TimeProvider;
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    timeProvider.Advance(TimeSpan.FromDays(2));

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    var result = await keyManager.GetAllKeys(tenant.Id, TestActors.UserPrincipal(user.Id, tenant.Id), TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);
    var key = Assert.Single(result.Value);
    // The counter survives the history window, so all three installs count even though two are old.
    Assert.Equal(3, key.UsageCount);
    Assert.NotNull(key.CreatorName);
  }

  [Fact]
  public async Task GetAllKeys_WhenADeviceWasInstalledWithTheKey_ReportsTheDeviceCount()
  {
    var dto = await CreateRevokeSubject("Installed With");
    var device = await _testApp.Services.CreateTestDevice(_tenantId);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var storedDevice = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
    storedDevice.AgentInstallerKeyId = dto.Id;
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);

    Assert.Equal(1, Assert.Single(await GetAllKeysAsync(_creator)).DeviceCount);
  }

  [Fact]
  public async Task GetAllKeys_WhenAUseLimitedKeyHasUsagesOlderThanTheHistoryWindow_CountsThemAll()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:AgentInstallerKeyHistoryDays", "1" }
      });

    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 2,
        expiration: null,
        friendlyName: "Old Usages Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(2));

    var result = await keyManager.GetAllKeys(tenant.Id, TestActors.UserPrincipal(user.Id, tenant.Id), TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);

    var key = Assert.Single(result.Value);
    Assert.Equal(2, key.UsageCount);
    Assert.Equal(InstallerKeyStatus.Exhausted, key.Status);
  }

  [Fact]
  public async Task GetAllKeys_WithoutOthersRead_ReturnsOnlyOwnKeys()
  {
    var otherUser = await _testApp.Services.CreateTestUser(_tenantId, email: $"other-{Guid.NewGuid():N}@test.local");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "My Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Key");

    var keys = await GetAllKeysAsync(_creator);
    Assert.Single(keys);
    Assert.Equal(_creatorId, keys[0].CreatorId);
  }

  [Fact]
  public async Task GetKeyUsages_ByNonCreatorWithoutOthersRead_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 3,
        expiration: null,
        friendlyName: "Test Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);

    var result = await _keyManager.GetKeyUsages(dto.Id, TestActors.UserPrincipal(Guid.NewGuid(), _tenantId), _tenantId, cancellationToken: TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);
  }

  [Fact]
  public async Task GetKeyUsages_FiltersOldUsageEntries()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:AgentInstallerKeyHistoryDays", "1" }
      });

    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var timeProvider = testApp.TimeProvider;
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    timeProvider.Advance(TimeSpan.FromDays(2));

    var result = await keyManager.GetKeyUsages(dto.Id, TestActors.UserPrincipal(user.Id, tenant.Id), tenant.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);
    Assert.Empty(result.Value.Items);
    Assert.Equal(1, result.Value.HistoryDays);
  }

  [Fact]
  public async Task GetKeyUsages_KeyNotFound_Fails()
  {
    var result = await _keyManager.GetKeyUsages(Guid.NewGuid(), _creator, _tenantId, cancellationToken: TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task GetKeyUsages_PaginatesAndReportsTotal()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Paged Key");

    for (var i = 0; i < 5; i++)
    {
      await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);
    }

    var result = await _keyManager.GetKeyUsages(dto.Id, _creator, _tenantId, page: 0, pageSize: 2, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);
    Assert.Equal(2, result.Value.Items.Count);
    Assert.Equal(5, result.Value.TotalItems);
    Assert.Equal(0, result.Value.Page);
    Assert.Equal(2, result.Value.PageSize);
  }

  [Fact]
  public async Task GetKeyUsages_ReturnsUsages()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 3,
        expiration: null,
        friendlyName: "Test Key");

    var device = await _testApp.Services.CreateTestDevice(_tenantId);
    var missingDeviceId = Guid.NewGuid();
    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id, device.Id, "1.2.3.4");
    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id, missingDeviceId, "5.6.7.8");

    var result = await _keyManager.GetKeyUsages(dto.Id, _creator, _tenantId, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value.Items.Count);

    var matched = result.Value.Items.Single(x => x.DeviceId == device.Id);
    Assert.Equal("1.2.3.4", matched.RemoteIpAddress);
    Assert.Equal(device.Name, matched.DeviceName);
    Assert.Equal(device.Alias, matched.DeviceAlias);

    var unmatched = result.Value.Items.Single(x => x.DeviceId == missingDeviceId);
    Assert.Equal("5.6.7.8", unmatched.RemoteIpAddress);
    Assert.Null(unmatched.DeviceName);
    Assert.Null(unmatched.DeviceAlias);
  }

  [Fact]
  public async Task GetKeyUsages_WhenAnotherTenantHasAMatchingDeviceName_DoesNotMatchIt()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var otherTenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"usage-search-tenant-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Tenant Search Key");

    // The usage names a device id that only exists in another tenant, so the tenant-scoped join must
    // not supply that device's name to the match.
    var foreignDevice = await testApp.Services.CreateTestDevice(otherTenant.Id);

    await using (var scope = testApp.Services.CreateAsyncScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var stored = await db.Devices.IgnoreQueryFilters().SingleAsync(x => x.Id == foreignDevice.Id, TestContext.Current.CancellationToken);
      stored.Name = "Foreign-Charlie";
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id, foreignDevice.Id);

    // Clear the recorded snapshot so the only possible source of the name is the device join.
    await using (var scope = testApp.Services.CreateAsyncScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var usage = await db.AgentInstallerKeyUsages.SingleAsync(x => x.AgentInstallerKeyId == dto.Id, TestContext.Current.CancellationToken);
      usage.DeviceName = null;
      usage.DeviceAlias = null;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var actor = TestActors.UserPrincipal(user.Id, tenant.Id);
    var result = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, search: "foreign", cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
    Assert.Empty(result.Value.Items);
  }

  [Fact]
  public async Task GetKeyUsages_WhenAUseLimitedKeyHasUsagesOlderThanTheHistoryWindow_FiltersThem()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:AgentInstallerKeyHistoryDays", "1" }
      });

    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 2,
        expiration: null,
        friendlyName: "Old Usages Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    testApp.TimeProvider.Advance(TimeSpan.FromDays(2));

    var result = await keyManager.GetKeyUsages(dto.Id, TestActors.UserPrincipal(user.Id, tenant.Id), tenant.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);
    // Usage rows are history for every key, so the retention window hides these old rows.
    Assert.Empty(result.Value.Items);
    Assert.Equal(1, result.Value.HistoryDays);
  }

  [Fact]
  public async Task GetKeyUsages_WhenRequestingASecondPage_SkipsTheFirstPage()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"usage-page2-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Second Page Key");

    for (var i = 0; i < 3; i++)
    {
      await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);
    }

    var actor = TestActors.UserPrincipal(user.Id, tenant.Id);
    var firstPage = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, page: 0, pageSize: 2, cancellationToken: TestContext.Current.CancellationToken);
    var secondPage = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, page: 1, pageSize: 2, cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(firstPage.IsSuccess, firstPage.Reason);
    Assert.True(secondPage.IsSuccess, secondPage.Reason);
    Assert.Equal(2, firstPage.Value.Items.Count);
    Assert.Equal(3, secondPage.Value.TotalItems);

    var secondRow = Assert.Single(secondPage.Value.Items);
    Assert.DoesNotContain(secondRow.Id, firstPage.Value.Items.Select(x => x.Id));
  }

  [Fact]
  public async Task GetKeyUsages_WhenSearchingByDeviceName_MatchesOnlyThatDevice()
  {
    // The search composes after a LeftJoin, so it has to translate on the relational provider.
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"usage-search-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Search Key");

    var matched = await testApp.Services.CreateTestDevice(tenant.Id);
    var other = await testApp.Services.CreateTestDevice(tenant.Id);

    await using (var scope = testApp.Services.CreateAsyncScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var stored = await db.Devices.SingleAsync(x => x.Id == matched.Id, TestContext.Current.CancellationToken);
      stored.Name = "Findable-Alpha";
      stored.AgentInstallerKeyId = dto.Id;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id, matched.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id, other.Id);

    var actor = TestActors.UserPrincipal(user.Id, tenant.Id);
    var result = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, search: "findable", cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
    var usage = Assert.Single(result.Value.Items);
    Assert.Equal(matched.Id, usage.DeviceId);
    Assert.Equal(1, result.Value.TotalItems);
  }

  [Fact]
  public async Task GetKeyUsages_WhenSearchingForADeletedDevice_MatchesTheRecordedName()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"usage-search-deleted-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Deleted Search Key");

    var device = await testApp.Services.CreateTestDevice(tenant.Id);

    await using (var scope = testApp.Services.CreateAsyncScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var stored = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
      stored.Name = "Ghost-Bravo";
      stored.AgentInstallerKeyId = dto.Id;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id, device.Id);

    await using (var scope = testApp.Services.CreateAsyncScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var stored = await db.Devices.SingleAsync(x => x.Id == device.Id, TestContext.Current.CancellationToken);
      db.Devices.Remove(stored);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var actor = TestActors.UserPrincipal(user.Id, tenant.Id);
    var result = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, search: "ghost", cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
    var usage = Assert.Single(result.Value.Items);
    Assert.Equal("Ghost-Bravo", usage.DeviceName);
  }

  [Fact]
  public async Task GetKeyUsages_WhenSearchIsALikeWildcard_MatchesItLiterally()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"usage-wildcard-{Guid.NewGuid():N}@test.local");
    var keyManager = testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Wildcard Key");

    var literal = await testApp.Services.CreateTestDevice(tenant.Id);
    var other = await testApp.Services.CreateTestDevice(tenant.Id);

    await using (var scope = testApp.Services.CreateAsyncScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var stored = await db.Devices.SingleAsync(x => x.Id == literal.Id, TestContext.Current.CancellationToken);
      stored.Name = "Disk-100%-Full";
      stored.AgentInstallerKeyId = dto.Id;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id, literal.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id, other.Id);

    var actor = TestActors.UserPrincipal(user.Id, tenant.Id);

    // An unescaped '%' would be a LIKE wildcard and match every row.
    var percent = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, search: "%", cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(percent.IsSuccess, percent.Reason);
    var usage = Assert.Single(percent.Value.Items);
    Assert.Equal(literal.Id, usage.DeviceId);

    var underscore = await keyManager.GetKeyUsages(dto.Id, actor, tenant.Id, search: "Disk_100", cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(underscore.IsSuccess, underscore.Reason);
    Assert.Empty(underscore.Value.Items);
  }

  [Fact]
  public async Task GetKeyUsages_WhenSomeEntriesAreOld_ReturnsOnlyRecent()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput,
      testDatabaseName: $"{Guid.NewGuid()}",
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:AgentInstallerKeyHistoryDays", "1" }
      });

    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var timeProvider = testApp.TimeProvider;
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);
    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    timeProvider.Advance(TimeSpan.FromDays(2));

    await InstallerKeyTestEnrollment.ConsumeTestUse(testApp.Services, keyManager, dto.Id);

    var result = await keyManager.GetKeyUsages(dto.Id, TestActors.UserPrincipal(user.Id, tenant.Id), tenant.Id, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);
    Assert.Single(result.Value.Items);
  }

  [Fact]
  public async Task GetKeyUsages_WhenTheDeviceWasDeleted_StillNamesTheDevice()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"deleted-device-{Guid.NewGuid():N}@test.local");

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Deleted Device Key");

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var enrolled = await coordinator.Enroll(
        dto.Id,
        dto.KeySecret,
        deviceDto,
        tagIds: null,
        publicKeyBase64: null,
        customerId: null,
        remoteIpAddress: null,
        TestContext.Current.CancellationToken);
      Assert.True(enrolled.IsSuccess, enrolled.Reason);
    }

    using (var scope = testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == deviceDto.Id, TestContext.Current.CancellationToken);
      db.Devices.Remove(storedDevice);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var result = await keyManager.GetKeyUsages(
      dto.Id,
      TestActors.UserPrincipal(user.Id, tenant.Id),
      tenant.Id,
      cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
    var usage = Assert.Single(result.Value.Items);
    Assert.Equal(deviceDto.Id, usage.DeviceId);
    Assert.Equal(deviceDto.Name, usage.DeviceName);
  }

  public async ValueTask InitializeAsync()
  {
    _testApp = await TestAppBuilder.CreateTestApp(_testOutput, testDatabaseName: $"{Guid.NewGuid()}");
    _timeProvider = _testApp.TimeProvider;
    _keyManager = (AgentInstallerKeyManager)_testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var tenant = await _testApp.Services.CreateTestTenant();
    var user = await _testApp.Services.CreateTestUser(tenant.Id, email: $"installer-{Guid.NewGuid():N}@test.local");
    _tenantId = tenant.Id;
    _creatorId = user.Id;
    _creator = TestActors.UserPrincipal(_creatorId, _tenantId);
  }

  [Fact]
  public async Task RenameKey_ByKeyCreator_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Original");

    var result = await _keyManager.RenameKey(dto.Id, "Renamed", _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(keyResult.IsSuccess);
    Assert.Equal("Renamed", keyResult.Value.FriendlyName);
  }

  [Fact]
  public async Task RenameKey_ByNonCreatorWithoutOthersWrite_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Original");

    var result = await _keyManager.RenameKey(dto.Id, "Hacked", TestActors.UserPrincipal(Guid.NewGuid(), _tenantId), _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(keyResult.IsSuccess);
    Assert.Equal("Original", keyResult.Value!.FriendlyName);
  }

  [Fact]
  public async Task RenameKey_CrossTenant_Fails()
  {
    var otherTenant = await _testApp.Services.CreateTestTenant();
    var otherUser = await _testApp.Services.CreateTestUser(otherTenant.Id, email: $"cross-rename-{Guid.NewGuid():N}@test.local");

    var dto = await _keyManager.CreateKey(
        tenantId: otherTenant.Id,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Tenant Key");

    var result = await _keyManager.RenameKey(dto.Id, "Hacked", _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task RevokeKey_AlreadyRevokedWithoutUninstall_WhenEscalatedToCompromised_UpdatesReasonAndCommandsTheSweep()
  {
    var dto = await CreateRevokeSubject("Escalated Key");
    var uninstaller = new CapturingUninstaller();
    var manager = BuildKeyManagerWith(uninstaller);

    var first = await manager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(first.IsSuccess, first.Reason);
    Assert.Equal(0, uninstaller.CallCount);

    var before = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(before.IsSuccess);
    var originalRevokedAt = before.Value.RevokedAt;

    // Advance the clock so the keeps-original-time assertion below can actually fail; a frozen clock would let a re-stamp write the same instant and pass vacuously.
    _timeProvider.Advance(TimeSpan.FromDays(3));

    var second = await manager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, _creator, _tenantId, TestContext.Current.CancellationToken);

    // The escalation commands the uninstall the first revoke could not, keeps the original revoke time,
    // and records the reason change as its own audit row. Before the fix this second revoke 409ed.
    Assert.True(second.IsSuccess, second.Reason);
    Assert.Equal(1, uninstaller.CallCount);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.Equal(InstallerKeyRevokedReason.Compromised, stored.Value.RevokedReason);
    Assert.Equal(originalRevokedAt, stored.Value.RevokedAt);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var auditRows = await db.AuditLogs
      .IgnoreQueryFilters()
      .CountAsync(
        x => x.ActionType == AuditLogActions.InstallerKeyRevoked && x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(2, auditRows);
  }

  [Fact]
  public async Task RevokeKey_AlreadyRevoked_KeepsOriginalTimeAndReason()
  {
    var dto = await CreateRevokeSubject("Double Revoke Key");
    var firstResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(firstResult.IsSuccess, firstResult.Reason);

    var first = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(first.IsSuccess);
    var originalRevokedAt = first.Value.RevokedAt;

    _timeProvider.Advance(TimeSpan.FromDays(3));
    var secondResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Other, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(secondResult.IsSuccess, secondResult.Reason);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.Equal(originalRevokedAt, stored.Value.RevokedAt);
    Assert.Equal(InstallerKeyRevokedReason.Retired, stored.Value.RevokedReason);
  }

  [Fact]
  public async Task RevokeKey_AlreadyRevoked_WritesNoSecondAuditRow()
  {
    var dto = await CreateRevokeSubject("Twice Audited Key");
    var actor = _creator;

    var firstResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(firstResult.IsSuccess, firstResult.Reason);

    var secondResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(secondResult.IsSuccess, secondResult.Reason);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var auditRows = await db.AuditLogs
      .IgnoreQueryFilters()
      .CountAsync(
        x => x.ActionType == AuditLogActions.InstallerKeyRevoked && x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(1, auditRows);
  }

  [Fact]
  public async Task RevokeKey_ByCreator_SetsRevokedAtAndReason()
  {
    var dto = await CreateRevokeSubject("Revoke Target");
    var before = _timeProvider.GetUtcNow();

    var result = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, _creator, _tenantId, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.NotNull(stored.Value.RevokedAt);
    Assert.InRange(stored.Value.RevokedAt!.Value, before, before + TimeSpan.FromSeconds(1));
    Assert.Equal(InstallerKeyRevokedReason.Compromised, stored.Value.RevokedReason);
  }

  [Fact]
  public async Task RevokeKey_ByNonCreatorWithoutOthersWrite_Fails()
  {
    var dto = await CreateRevokeSubject("Not My Key");

    var result = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.UserPrincipal(Guid.NewGuid(), _tenantId), _tenantId, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);
  }

  // The in-memory provider completes its async calls synchronously, so two revokes only overlap
  // against a real provider.
  [Fact]
  public async Task RevokeKey_Concurrent_OnPostgres_RevokesOnce()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"pg-racing-{Guid.NewGuid():N}@test.local");
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var caller = TestActors.UserPrincipal(user.Id, tenant.Id);

    var dto = await keyManager.CreateKey(
      tenantId: tenant.Id,
      creatorId: user.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Racing Revokes Key");

    var results = await Task.WhenAll(
      keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, caller, tenant.Id, TestContext.Current.CancellationToken),
      keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, caller, tenant.Id, TestContext.Current.CancellationToken));

    Assert.All(results, result => Assert.True(result.IsSuccess, result.Reason));

    using var scope = testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var auditRows = await db.AuditLogs
      .IgnoreQueryFilters()
      .CountAsync(
        x => x.ActionType == AuditLogActions.InstallerKeyRevoked && x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(1, auditRows);
  }

  [Fact]
  public async Task RevokeKey_CrossTenant_Fails()
  {
    var otherTenant = await _testApp.Services.CreateTestTenant();
    var otherUser = await _testApp.Services.CreateTestUser(otherTenant.Id, email: $"cross-revoke-{Guid.NewGuid():N}@test.local");
    var dto = await _keyManager.CreateKey(
        tenantId: otherTenant.Id,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Tenant Key");

    var result = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  // The in-memory provider ignores the value converter, so only a relational run proves the reason
  // survives the round trip through it.
  [Fact]
  public async Task RevokeKey_OnPostgres_PersistsReason()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"pg-revoke-{Guid.NewGuid():N}@test.local");
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Postgres Revoke Key");

    var result = await keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, TestActors.UserPrincipal(user.Id, tenant.Id), tenant.Id, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);

    using var scope = testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var matched = await db.AgentInstallerKeys
      .CountAsync(x => x.Id == dto.Id && x.RevokedReason == InstallerKeyRevokedReason.Compromised,
        TestContext.Current.CancellationToken);
    Assert.Equal(1, matched);
  }

  [Fact]
  public async Task RevokeKey_WhenReasonIsInvalid_ReturnsValidationFailed()
  {
    var dto = await CreateRevokeSubject("Invalid Reason Key");

    var result = await _keyManager.RevokeKey(
      dto.Id,
      (InstallerKeyRevokedReason)999,
      _creator,
      _tenantId,
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.ValidationFailed, result.ErrorCode);
  }

  [Fact]
  public async Task RevokeKey_WhenSweeping_DetachesTheUninstallFromTheRequestToken()
  {
    // A key that orders an uninstall on revoke, so the sweep runs.
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Sweep Target",
        revokeAutoUninstalls: true);

    var uninstaller = new CapturingUninstaller();
    var manager = BuildKeyManagerWith(uninstaller);

    using var requestCts = new CancellationTokenSource();
    var result = await manager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, requestCts.Token);
    Assert.True(result.IsSuccess, result.Reason);

    // The sweep ran on a token of its own, so cancelling the request cannot reach it. Before the fix
    // the sweep inherited the request token, and this assertion failed because the two were equal.
    Assert.Equal(1, uninstaller.CallCount);
    Assert.NotEqual(requestCts.Token, uninstaller.ReceivedToken);

    requestCts.Cancel();
    Assert.False(uninstaller.ReceivedToken.IsCancellationRequested);
  }

  [Fact]
  public async Task RevokeKey_WritesAuditLogNamingTheActor()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Audited Key",
      revokeBlocksAuth: true);
    var actor = _creator;

    var result = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Compromised, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var log = await db.AuditLogs
      .IgnoreQueryFilters()
      .SingleAsync(x =>
        x.ActionType == AuditLogActions.InstallerKeyRevoked &&
        x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(_creatorId, log.ActorPrincipalId);
    Assert.Equal(_tenantId, log.OwningTenantId);
    Assert.Equal(AuditLogTargetTypes.AgentInstallerKey, log.TargetType);
    Assert.Contains("Compromised", log.AfterJson);
    Assert.Contains("\"revokeBlocksAuth\":true", log.AfterJson);
  }

  [Fact]
  public async Task UnrevokeKey_ByCreator_ClearsRevocationAndWritesAudit()
  {
    var dto = await CreateRevokeSubject("Unrevoke Target");
    var actor = _creator;
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.Null(stored.Value.RevokedAt);
    Assert.Null(stored.Value.RevokedReason);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var log = await db.AuditLogs
      .IgnoreQueryFilters()
      .SingleAsync(x =>
        x.ActionType == AuditLogActions.InstallerKeyUnrevoked &&
        x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(_creatorId, log.ActorPrincipalId);
    Assert.Equal(AuditLogTargetTypes.AgentInstallerKey, log.TargetType);
    Assert.Contains("Retired", log.BeforeJson);
  }

  [Fact]
  public async Task UnrevokeKey_ByNonCreatorWithoutOthersWrite_Fails()
  {
    var dto = await CreateRevokeSubject("Not My Key");
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.UnrevokeKey(dto.Id, TestActors.UserPrincipal(Guid.NewGuid(), _tenantId), _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);
  }

  [Fact]
  public async Task UnrevokeKey_CrossTenant_Fails()
  {
    var otherTenant = await _testApp.Services.CreateTestTenant();
    var otherUser = await _testApp.Services.CreateTestUser(otherTenant.Id, email: $"cross-unrevoke-{Guid.NewGuid():N}@test.local");
    var dto = await _keyManager.CreateKey(
      tenantId: otherTenant.Id,
      creatorId: otherUser.Id,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Other Tenant Key");
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, TestActors.UserPrincipal(otherUser.Id, otherTenant.Id), otherTenant.Id, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.UnrevokeKey(dto.Id, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task UnrevokeKey_ThenRevokeWithNewReason_Succeeds()
  {
    var dto = await CreateRevokeSubject("Reason Fix Key");
    var actor = _creator;
    var first = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(first.IsSuccess, first.Reason);

    var unrevoke = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(unrevoke.IsSuccess, unrevoke.Reason);

    var second = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Compromised, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(second.IsSuccess, second.Reason);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.Equal(InstallerKeyRevokedReason.Compromised, stored.Value.RevokedReason);
  }

  [Fact]
  public async Task UnrevokeKey_WhenAllowedUsesAreSpent_ReturnsConflict()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Spent Restore Key");
    var actor = _creator;
    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Conflict, result.ErrorCode);
    Assert.Contains("expired or spent", result.Reason);
  }

  [Fact]
  public async Task UnrevokeKey_WhenKeyAutoUninstalls_ReturnsConflict()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: null,
      friendlyName: "Auto Uninstall Key",
      revokeAutoUninstalls: true);
    var actor = _creator;
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Conflict, result.ErrorCode);
  }

  [Fact]
  public async Task UnrevokeKey_WhenKeyIsExpired_ReturnsConflict()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: _timeProvider.GetUtcNow().AddHours(1),
      friendlyName: "Expired Restore Key");
    var actor = _creator;
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var result = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Conflict, result.ErrorCode);
    Assert.Contains("expired or spent", result.Reason);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.NotNull(stored.Value.RevokedAt);
  }

  [Fact]
  public async Task UnrevokeKey_WhenNotRevoked_WritesNoAuditRow()
  {
    var dto = await CreateRevokeSubject("Untouched Key");
    var actor = _creator;

    var result = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var count = await db.AuditLogs
      .IgnoreQueryFilters()
      .CountAsync(x => x.TargetId == dto.Id, TestContext.Current.CancellationToken);
    Assert.Equal(0, count);
  }

  [Fact]
  public async Task UnrevokeKey_WhenRevokedAsCompromised_ReturnsConflict()
  {
    var dto = await CreateRevokeSubject("Compromised Key");
    var actor = _creator;
    var revoke = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Compromised, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.UnrevokeKey(dto.Id, actor, _tenantId, TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Conflict, result.ErrorCode);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.NotNull(stored.Value.RevokedAt);
    Assert.Equal(InstallerKeyRevokedReason.Compromised, stored.Value.RevokedReason);
  }

  [Fact]
  public async Task ValidateKey_DoesNotConsumeUsage()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Test Key");

    for (var i = 0; i < 5; i++)
    {
      var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
      Assert.True(validateResult.IsSuccess);
    }

    var finalResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(finalResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenAutoDeleteKeyExpires_RemovesKey()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: _timeProvider.GetLocalNow().AddHours(1),
      friendlyName: "Expiring Auto Delete Key",
      autoDelete: true);

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var result = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(result.IsSuccess);
    Assert.False((await _keyManager.TryGetKey(dto.Id, _tenantId)).IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenBothLimitsSetAndTimeRunsOutFirst_ReportsExpiredReason()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 3,
        expiration: _timeProvider.GetUtcNow() + TimeSpan.FromHours(1),
        friendlyName: "Both Limits");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(validateResult.IsSuccess);
    Assert.Equal("Key has expired", validateResult.Reason);
  }

  [Fact]
  public async Task ValidateKey_WhenBothLimitsSetAndUsesRunOutFirst_ReportsUsesExhaustedReason()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 3,
        expiration: _timeProvider.GetUtcNow() + TimeSpan.FromHours(1),
        friendlyName: "Both Limits");

    for (var i = 0; i < 3; i++)
    {
      await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);
    }

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(validateResult.IsSuccess);
    Assert.Equal("Key has no allowed installs remaining", validateResult.Reason);
  }

  [Fact]
  public async Task ValidateKey_WhenExpirationNotPassed_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: _timeProvider.GetLocalNow().AddHours(1),
      friendlyName: null);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.True(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenExpirationPassed_Fails()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: null,
      expiration: _timeProvider.GetLocalNow().AddHours(1),
      friendlyName: null);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess);

    for (var i = 0; i < 5; i++)
    {
      _timeProvider.Advance(TimeSpan.FromMinutes(10));
      validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
      Assert.True(validateResult.IsSuccess);
    }

    _timeProvider.Advance(TimeSpan.FromHours(1));
    validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
    Assert.Equal("Key has expired", validateResult.Reason);
  }

  [Fact]
  public async Task ValidateKey_WhenExpirationPassed_RejectsAndKeepsKey()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: _timeProvider.GetLocalNow().AddHours(1),
        friendlyName: "Test Key");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);

    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenKeyDoesNotExist_Fails()
  {
    var validateResult = await _keyManager.ValidateKey(Guid.NewGuid(), "asdf");
    Assert.False(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenKeyRevoked_Fails()
  {
    var dto = await CreateRevokeSubject("Revoked Validate Key");

    var before = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(before.IsSuccess);

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);
    Assert.Equal("Key has been revoked and its agents are being uninstalled", result.Reason);
  }

  [Fact]
  public async Task ValidateKey_WhenNoLimitsSet_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenRevokedKeyDoesNotUninstall_ReportsRevocation()
  {
    var dto = await CreateRevokeSubject("Retired Key");

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, _creator, _tenantId, TestContext.Current.CancellationToken);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
    Assert.Equal("Key has been revoked", validateResult.Reason);
  }

  [Fact]
  public async Task ValidateKey_WhenTheEnrolledDeviceIsDeleted_RemovesTheAutoDeleteKey()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"auto-delete-{Guid.NewGuid():N}@test.local");

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Enrolled Auto Delete Key",
        autoDelete: true);

    var deviceDto = TestDeviceDtos.Create(tenant.Id);

    using (var scope = testApp.CreateScope())
    {
      var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
      var enrolled = await coordinator.Enroll(
        dto.Id,
        dto.KeySecret,
        deviceDto,
        tagIds: null,
        publicKeyBase64: null,
        customerId: null,
        remoteIpAddress: null,
        TestContext.Current.CancellationToken);
      Assert.True(enrolled.IsSuccess, enrolled.Reason);
    }

    // The device the key installed keeps the key alive so revocation can still reach it.
    Assert.False((await keyManager.ValidateKey(dto.Id, dto.KeySecret)).IsSuccess);
    Assert.True((await keyManager.TryGetKey(dto.Id, tenant.Id)).IsSuccess);

    using (var scope = testApp.CreateScope())
    {
      await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var storedDevice = await db.Devices.SingleAsync(x => x.Id == deviceDto.Id, TestContext.Current.CancellationToken);
      db.Devices.Remove(storedDevice);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    Assert.False((await keyManager.ValidateKey(dto.Id, dto.KeySecret)).IsSuccess);
    Assert.False((await keyManager.TryGetKey(dto.Id, tenant.Id)).IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenUsesExhaustedOnAutoDeleteKeyWithOnlyUses_RemovesTheKey()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Auto Delete Uses",
        autoDelete: true);

    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);

    var second = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(second.IsSuccess);
    Assert.Equal("Key has no allowed installs remaining", second.Reason);

    Assert.False((await _keyManager.TryGetKey(dto.Id, _tenantId)).IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenUsesRunOut_ReportsExhaustedReason()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: _timeProvider.GetUtcNow().AddDays(1),
      friendlyName: "One Install Key");

    await InstallerKeyTestEnrollment.ConsumeTestUse(_testApp.Services, _keyManager, dto.Id);

    var second = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(second.IsSuccess);
    Assert.Equal("Key has no allowed installs remaining", second.Reason);
  }

  [Fact]
  public async Task ValidateKey_WithIncorrectKeyId_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var validateResult = await _keyManager.ValidateKey(Guid.NewGuid(), dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WithKeyId_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess);
  }

  private AgentInstallerKeyManager BuildKeyManagerWith(IInstallerKeyUninstaller uninstaller) =>
    new(
      _testApp.Services.GetRequiredService<TimeProvider>(),
      _testApp.Services.GetRequiredService<IDbContextFactory<AppDb>>(),
      _testApp.Services.GetRequiredService<IPasswordHasher<string>>(),
      _testApp.Services.GetRequiredService<IAuditLogFactory>(),
      _testApp.Services.GetRequiredService<IOptions<AppOptions>>(),
      _testApp.Services.GetRequiredService<ILogger<AgentInstallerKeyManager>>(),
      _testApp.Services.GetRequiredService<IAsyncLock>(),
      uninstaller,
      _testApp.Services.GetRequiredService<IPermissionEvaluator>(),
      _testApp.Services.GetRequiredService<IResourceDescriptorFactory>());

  private async Task<InternalDtos.CreateInstallerKeyResponseDto> CreateRevokeSubject(string friendlyName) =>
    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        allowedUses: null,
        expiration: null,
        friendlyName: friendlyName);

  private async Task<InternalDtos.CreateInstallerKeyResponseDto> CreateSingleUseAutoDeleteKey() =>
    await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Single Use Auto Delete Key",
      autoDelete: true);

  private async Task<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>> GetAllKeysAsync(ClaimsPrincipal caller)
  {
    var result = await _keyManager.GetAllKeys(_tenantId, caller, TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess, result.Reason);
    return result.Value;
  }

  private sealed class CapturingUninstaller : IInstallerKeyUninstaller
  {
    public int CallCount { get; private set; }

    public CancellationToken ReceivedToken { get; private set; }

    public Task UninstallOnlineDevices(Guid keyId, Guid tenantId, CancellationToken cancellationToken)
    {
      CallCount++;
      ReceivedToken = cancellationToken;
      return Task.CompletedTask;
    }
  }
}
