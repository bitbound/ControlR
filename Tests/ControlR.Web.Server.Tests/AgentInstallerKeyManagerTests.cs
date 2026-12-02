using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.Web.Server.Tests;

public class AgentInstallerKeyManagerTests(ITestOutputHelper testOutput) : IAsyncLifetime
{
  private readonly ITestOutputHelper _testOutput = testOutput;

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
  public async Task CreateKey_UsageBased_Sets24HourExpiration()
  {
    var before = _timeProvider.GetUtcNow();
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 5,
        expiration: null,
        friendlyName: "Test Key");

    Assert.NotNull(dto.Expiration);
    Assert.InRange(dto.Expiration!.Value, before + TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1), before + TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));
  }

  [Fact]
  public async Task CreateKey_WhenBothLimitsGiven_StoresUsageBasedTypeAndKeepsBoth()
  {
    var expiration = _timeProvider.GetUtcNow() + TimeSpan.FromDays(7);
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: 3,
        expiration: expiration,
        friendlyName: "Both Limits");

    var stored = (await _keyManager.TryGetKey(dto.Id, _tenantId)).Value!;

    Assert.Equal(InstallerKeyType.UsageBased, stored.KeyType);
    Assert.Equal(3u, stored.AllowedUses);
    Assert.Equal(expiration, stored.Expiration);
  }

  [Fact]
  public async Task CreateKey_WhenDeclaredTimeBasedCarriesUses_KeepsTheUseLimit()
  {
    var expiration = _timeProvider.GetUtcNow() + TimeSpan.FromHours(6);
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.TimeBased,
        allowedUses: 4,
        expiration: expiration,
        friendlyName: "Called TimeBased");

    var stored = (await _keyManager.TryGetKey(dto.Id, _tenantId)).Value!;

    Assert.Equal(InstallerKeyType.UsageBased, stored.KeyType);
    Assert.Equal(4u, stored.AllowedUses);
    Assert.Equal(expiration, stored.Expiration);
  }

  [Fact]
  public async Task CreateKey_WhenDeclaredUsageBasedCarriesExpiration_KeepsBothLimits()
  {
    var expiration = _timeProvider.GetUtcNow() + TimeSpan.FromDays(3);
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 2,
        expiration: expiration,
        friendlyName: "Called UsageBased");

    var stored = (await _keyManager.TryGetKey(dto.Id, _tenantId)).Value!;

    Assert.Equal(InstallerKeyType.UsageBased, stored.KeyType);
    Assert.Equal(2u, stored.AllowedUses);
    Assert.Equal(expiration, stored.Expiration);
  }

  [Fact]
  public async Task CreateKey_WhenNoLimitsGiven_StoresPersistentType()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: null,
        expiration: null,
        friendlyName: "No Limits");

    var stored = (await _keyManager.TryGetKey(dto.Id, _tenantId)).Value!;

    Assert.Equal(InstallerKeyType.Persistent, stored.KeyType);
    Assert.Null(stored.Expiration);
    Assert.Null(stored.AllowedUses);
  }

  [Fact]
  public async Task CreateKey_WithRevocationPolicy_ReturnsAndStoresFlags()
  {
    var created = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Policy Key",
        revokeBlocksAuth: true,
        revokeAutoUninstalls: true,
        autoDelete: true);

    Assert.True(created.RevokeBlocksAuth);
    Assert.True(created.RevokeAutoUninstalls);
    Assert.True(created.AutoDelete);

    var keys = await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: true);
    var key = Assert.Single(keys);
    Assert.True(key.RevokeBlocksAuth);
    Assert.True(key.RevokeAutoUninstalls);
    Assert.True(key.AutoDelete);
    Assert.Null(key.RevokedAt);
    Assert.Null(key.RevokedReason);
  }

  [Fact]
  public async Task DeleteKey_ByAdmin_Succeeds()
  {
    var otherUser = await _testApp.Services.CreateTestUser(_tenantId, email: $"other-{Guid.NewGuid():N}@test.local");

    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var result = await _keyManager.DeleteKey(dto.Id, _creatorId, _tenantId, isTenantAdmin: true);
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var result = await _keyManager.DeleteKey(dto.Id, _creatorId, _tenantId, isTenantAdmin: false);
    Assert.True(result.IsSuccess);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.False(keyResult.IsSuccess);
  }

  [Fact]
  public async Task DeleteKey_ByNonCreatorNonAdmin_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var otherUserId = Guid.NewGuid();
    var result = await _keyManager.DeleteKey(dto.Id, otherUserId, _tenantId, isTenantAdmin: false);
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Tenant Key");

    var result = await _keyManager.DeleteKey(dto.Id, _creatorId, _tenantId, isTenantAdmin: true);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task DeleteKey_KeyNotFound_Fails()
  {
    var result = await _keyManager.DeleteKey(Guid.NewGuid(), _creatorId, _tenantId, isTenantAdmin: false);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  public async ValueTask DisposeAsync()
  {
    await _testApp.DisposeAsync();
  }

  [Fact]
  public async Task GetAllKeys_Admin_ReturnsAllTenantKeys()
  {
    var otherUser = await _testApp.Services.CreateTestUser(_tenantId, email: $"other-{Guid.NewGuid():N}@test.local");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "My Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Key");

    var keys = await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: true);
    Assert.Equal(2, keys.Count);
  }

  [Fact]
  public async Task GetAllKeys_FiltersOldUsageEntriesFromSummary()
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    timeProvider.Advance(TimeSpan.FromDays(2));

    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    var keys = await keyManager.GetAllKeys(tenant.Id, user.Id, isTenantAdmin: true);
    var key = Assert.Single(keys);
    Assert.Equal(1, key.UsageCount);
    Assert.NotNull(key.CreatorName);
  }

  [Fact]
  public async Task GetAllKeys_KeepsExpiredKeysListed()
  {
    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Valid Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.TimeBased,
        allowedUses: null,
        expiration: _timeProvider.GetLocalNow().AddHours(1),
        friendlyName: "Expiring Key");

    var keys = await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: true);
    Assert.Equal(2, keys.Count);

    _timeProvider.Advance(TimeSpan.FromHours(2));

    keys = await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: true);
    Assert.Equal(2, keys.Count);
    Assert.Contains("Valid Key", keys.Select(x => x.FriendlyName));
    Assert.Contains("Expiring Key", keys.Select(x => x.FriendlyName));
  }

  [Fact]
  public async Task GetAllKeys_NonAdmin_ReturnsOnlyOwnKeys()
  {
    var otherUser = await _testApp.Services.CreateTestUser(_tenantId, email: $"other-{Guid.NewGuid():N}@test.local");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "My Key");

    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: otherUser.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Key");

    var keys = await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: false);
    Assert.Single(keys);
    Assert.Equal(_creatorId, keys[0].CreatorId);
  }

  [Fact]
  public async Task GetAllKeys_ReturnsExpiredTimeBasedKey()
  {
    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.TimeBased,
        allowedUses: null,
        expiration: _timeProvider.GetLocalNow().AddHours(1),
        friendlyName: "Expiring");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var keys = await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: true);
    Assert.Single(keys);
    Assert.Equal("Expiring", keys[0].FriendlyName);
  }

  [Fact]
  public async Task GetKeyUsages_ByNonCreatorNonAdmin_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 3,
        expiration: null,
        friendlyName: "Test Key");

    await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    var result = await _keyManager.GetKeyUsages(dto.Id, Guid.NewGuid(), _tenantId, isTenantAdmin: false);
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    timeProvider.Advance(TimeSpan.FromDays(2));

    var result = await keyManager.GetKeyUsages(dto.Id, user.Id, tenant.Id, isTenantAdmin: true);
    Assert.True(result.IsSuccess);
    Assert.Empty(result.Value);
  }

  [Fact]
  public async Task GetKeyUsages_KeyNotFound_Fails()
  {
    var result = await _keyManager.GetKeyUsages(Guid.NewGuid(), _creatorId, _tenantId, isTenantAdmin: false);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task GetKeyUsages_ReturnsUsages()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 3,
        expiration: null,
        friendlyName: "Test Key");

    var deviceId = Guid.NewGuid();
    await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, deviceId, "1.2.3.4", cancellationToken: TestContext.Current.CancellationToken);

    var result = await _keyManager.GetKeyUsages(dto.Id, _creatorId, _tenantId, isTenantAdmin: false);
    Assert.True(result.IsSuccess);
    Assert.Single(result.Value);
    Assert.Equal(deviceId, result.Value[0].DeviceId);
    Assert.Equal("1.2.3.4", result.Value[0].RemoteIpAddress);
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
  }

  [Fact]
  public async Task RenameKey_ByKeyCreator_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Original");

    var result = await _keyManager.RenameKey(dto.Id, "Renamed", _creatorId, _tenantId, isTenantAdmin: false);
    Assert.True(result.IsSuccess);

    var keyResult = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(keyResult.IsSuccess);
    Assert.Equal("Renamed", keyResult.Value.FriendlyName);
  }

  [Fact]
  public async Task RenameKey_ByNonCreatorNonAdmin_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Original");

    var result = await _keyManager.RenameKey(dto.Id, "Hacked", Guid.NewGuid(), _tenantId, isTenantAdmin: false);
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Tenant Key");

    var result = await _keyManager.RenameKey(dto.Id, "Hacked", _creatorId, _tenantId, isTenantAdmin: true);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  [Fact]
  public async Task RevokeKey_AlreadyRevoked_KeepsOriginalTimeAndReason()
  {
    var dto = await CreateRevokeSubject("Double Revoke Key");
    var firstResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);
    Assert.True(firstResult.IsSuccess, firstResult.Reason);

    var first = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(first.IsSuccess);
    var originalRevokedAt = first.Value.RevokedAt;

    _timeProvider.Advance(TimeSpan.FromDays(3));
    var secondResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);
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
    var actor = TestActors.User(_creatorId);

    var firstResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, actor, _tenantId, isTenantAdmin: false);
    Assert.True(firstResult.IsSuccess, firstResult.Reason);

    var secondResult = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, actor, _tenantId, isTenantAdmin: false);
    Assert.True(secondResult.IsSuccess, secondResult.Reason);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var auditRows = await db.AuthorizationChangeLogs
      .IgnoreQueryFilters()
      .CountAsync(
        x => x.ActionType == AuthorizationChangeLogActions.InstallerKeyRevoked && x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(1, auditRows);
  }

  [Fact]
  public async Task RevokeKey_ByCreator_SetsRevokedAtAndReason()
  {
    var dto = await CreateRevokeSubject("Revoke Target");
    var before = _timeProvider.GetUtcNow();

    var result = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);

    Assert.True(result.IsSuccess, result.Reason);
    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.NotNull(stored.Value.RevokedAt);
    Assert.InRange(stored.Value.RevokedAt!.Value, before, before + TimeSpan.FromSeconds(1));
    Assert.Equal(InstallerKeyRevokedReason.Compromised, stored.Value.RevokedReason);
  }

  [Fact]
  public async Task RevokeKey_ByNonCreatorNonAdmin_Fails()
  {
    var dto = await CreateRevokeSubject("Not My Key");

    var result = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.User(), _tenantId, isTenantAdmin: false);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Other Tenant Key");

    var result = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.User(_creatorId), _tenantId, isTenantAdmin: true);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.NotFound, result.ErrorCode);
  }

  // The in-memory provider ignores the value converter, so only a relational run proves
  // RevokedReason reaches the database as its name.
  [Fact]
  public async Task RevokeKey_OnPostgres_StoresReasonAsEnumName()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput, useInMemoryDatabase: false);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: $"pg-revoke-{Guid.NewGuid():N}@test.local");
    var keyManager = (AgentInstallerKeyManager)testApp.Services.GetRequiredService<IAgentInstallerKeyManager>();

    var dto = await keyManager.CreateKey(
        tenantId: tenant.Id,
        creatorId: user.Id,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Postgres Revoke Key");

    var result = await keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, TestActors.User(user.Id), tenant.Id, isTenantAdmin: false);
    Assert.True(result.IsSuccess, result.Reason);

    using var scope = testApp.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var matchedByName = await db.AgentInstallerKeys
      .CountAsync(x => x.Id == dto.Id && x.RevokedReason == InstallerKeyRevokedReason.Compromised,
        TestContext.Current.CancellationToken);
    Assert.Equal(1, matchedByName);
  }

  [Fact]
  public async Task RevokeKey_WithoutReason_RevokesWithNullReason()
  {
    var dto = await CreateRevokeSubject("No Reason Key");

    var result = await _keyManager.RevokeKey(dto.Id, null, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);

    Assert.True(result.IsSuccess, result.Reason);
    var stored = await _keyManager.TryGetKey(dto.Id, _tenantId);
    Assert.True(stored.IsSuccess);
    Assert.NotNull(stored.Value.RevokedAt);
    Assert.Null(stored.Value.RevokedReason);
  }

  [Fact]
  public async Task RevokeKey_WritesAuditLogNamingTheActor()
  {
    var dto = await CreateRevokeSubject("Audited Key");
    var actor = TestActors.User(_creatorId);

    var result = await _keyManager.RevokeKey(dto.Id, InstallerKeyRevokedReason.Compromised, actor, _tenantId, isTenantAdmin: false);
    Assert.True(result.IsSuccess, result.Reason);

    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var log = await db.AuthorizationChangeLogs
      .IgnoreQueryFilters()
      .SingleAsync(x =>
        x.ActionType == AuthorizationChangeLogActions.InstallerKeyRevoked &&
        x.TargetId == dto.Id,
        TestContext.Current.CancellationToken);

    Assert.Equal(_creatorId, log.ActorPrincipalId);
    Assert.Equal(_tenantId, log.OwningTenantId);
    Assert.Contains("Compromised", log.AfterJson);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_Concurrent_DoesNotExceedAllowedUses()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.UsageBased,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Concurrent Key");

    const int attempts = 8;
    var tasks = Enumerable.Range(0, attempts).Select(_ =>
      _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken));

    var results = await Task.WhenAll(tasks);

    Assert.Equal(1, results.Count(r => r.IsSuccess));
  }

  [Fact]
  public async Task ValidateAndConsumeKey_DoesNotShowExpiredUsageEntries()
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    timeProvider.Advance(TimeSpan.FromDays(2));

    await keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    var result = await keyManager.GetKeyUsages(dto.Id, user.Id, tenant.Id, isTenantAdmin: true);
    Assert.True(result.IsSuccess);
    Assert.Single(result.Value);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_RecordsRemoteIpAddress()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Test Key");

    var remoteIp = "192.168.1.100";
    var deviceId = Guid.NewGuid();
    var validateResult = await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, deviceId, remoteIp, cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_UsageBasedKey_ExpiredAfter24Hours_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 10,
        expiration: null,
        friendlyName: "Test Key");

    _timeProvider.Advance(TimeSpan.FromHours(25));
    var result = await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_WhenKeyRevoked_DoesNotConsumeUsage()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Revoked Consume Key");

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.ValidateAndConsumeKey(
      dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);

    var usages = await _keyManager.GetKeyUsages(dto.Id, _creatorId, _tenantId, isTenantAdmin: false);
    Assert.True(usages.IsSuccess);
    Assert.Empty(usages.Value);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_WhenOnlyUsesSet_IgnoresTheClockUntilUsesRunOut()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: 2,
        expiration: null,
        friendlyName: "Uses Only");

    for (var i = 0; i < 2; i++)
    {
      var consumed = await _keyManager.ValidateAndConsumeKey(
        dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
      Assert.True(consumed.IsSuccess, consumed.Reason);
    }

    _timeProvider.Advance(TimeSpan.FromDays(365));

    var result = await _keyManager.ValidateAndConsumeKey(
      dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.UsesExhausted, result);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_WhenTimeBasedKeyExpired_RejectsRequest()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.TimeBased,
        allowedUses: null,
        expiration: _timeProvider.GetLocalNow().AddHours(1),
        friendlyName: "Test Key");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var result = await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.BadRequest, result.ErrorCode);
    Assert.Contains("expired", result.Reason, StringComparison.OrdinalIgnoreCase);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_WhenTokenIsCancelled_DoesNotConsumeUsage()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.UsageBased,
      allowedUses: 1,
      expiration: null,
      friendlyName: "Cancelled Key");

    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: cts.Token));

    var usages = await _keyManager.GetKeyUsages(dto.Id, _creatorId, _tenantId, isTenantAdmin: false);
    Assert.True(usages.IsSuccess);
    Assert.Empty(usages.Value);
  }

  [Theory]
  [InlineData(1)]
  [InlineData(5)]
  [InlineData(10)]
  public async Task ValidateAndConsumeKey_WhenUsageBasedKeyExistsAndUsedUp_Fails(uint allowedUses)
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.UsageBased,
      allowedUses: allowedUses,
      expiration: null,
      friendlyName: null);

    for (var i = 0; i < allowedUses; i++)
    {
      var validateResult = await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
      Assert.True(validateResult.IsSuccess);
    }

    var finalValidateResult = await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.False(finalValidateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateAndConsumeKey_WhenUsageBasedKeyExists_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.UsageBased,
      allowedUses: 1,
      expiration: null,
      friendlyName: null);

    var validateResult = await _keyManager.ValidateAndConsumeKey(dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_DoesNotConsumeUsage()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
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
  public async Task ValidateKey_LegacyRowStoredAsUnknownType_ReportsIncompleteCause()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: null,
        expiration: null,
        friendlyName: "Legacy Unknown");

    await SetStoredKeyAsync(dto.Id, key => key.KeyType = InstallerKeyType.Unknown);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.Incomplete, validateResult);
  }

  [Fact]
  public async Task ValidateKey_LegacyRowWithNoLimitsAndAutoDelete_RemovesTheKey()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: null,
        expiration: null,
        friendlyName: "Legacy Auto Delete",
        autoDelete: true);

    await SetStoredKeyAsync(dto.Id, key => key.KeyType = InstallerKeyType.Unknown);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);

    Assert.Empty(await _keyManager.GetAllKeys(_tenantId, _creatorId, isTenantAdmin: true));
  }

  [Fact]
  public async Task ValidateKey_LegacyTimeBasedRowWithoutExpiration_ReportsIncompleteCause()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.TimeBased,
        allowedUses: null,
        expiration: _timeProvider.GetUtcNow() + TimeSpan.FromHours(1),
        friendlyName: "Legacy TimeBased");

    // Validity reads only the limits, so without the stored type this row would become a permanent key.
    await SetStoredKeyAsync(dto.Id, key => key.Expiration = null);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.Incomplete, validateResult);
  }

  [Fact]
  public async Task ValidateKey_UsageBasedKey_ExpiredAfter24Hours_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.UsageBased,
        allowedUses: 10,
        expiration: null,
        friendlyName: "Test Key");

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess);

    _timeProvider.Advance(TimeSpan.FromHours(25));
    validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenBothLimitsSetAndTimeRunsOutFirst_ReportsExpiredCause()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: 3,
        expiration: _timeProvider.GetUtcNow() + TimeSpan.FromHours(1),
        friendlyName: "Both Limits");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.Expired, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenBothLimitsSetAndUsesRunOutFirst_ReportsUsesExhaustedCause()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: 3,
        expiration: _timeProvider.GetUtcNow() + TimeSpan.FromHours(1),
        friendlyName: "Both Limits");

    for (var i = 0; i < 3; i++)
    {
      var consumed = await _keyManager.ValidateAndConsumeKey(
        dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
      Assert.True(consumed.IsSuccess, consumed.Reason);
    }

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.UsesExhausted, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenKeyDoesNotExist_Fails()
  {
    var validateResult = await _keyManager.ValidateKey(Guid.NewGuid(), "asdf");
    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.UnknownKey, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenKeyIdIsEmpty_ReportsUnknownKeyCause()
  {
    var validateResult = await _keyManager.ValidateKey(Guid.Empty, "asdf");
    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.UnknownKey, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenKeyRevoked_Fails()
  {
    var dto = await CreateRevokeSubject("Revoked Validate Key");

    var before = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(before.IsSuccess);

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Compromised, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var result = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(result.IsSuccess);
    Assert.Equal(HttpResultErrorCode.Forbidden, result.ErrorCode);
  }

  [Fact]
  public async Task ValidateKey_WhenPersistentKeyExists_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenRevokedKeyDoesNotUninstall_ReportsRevokedAuthBlockedCause()
  {
    var dto = await CreateRevokeSubject("Retired Key");

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.RevokedAuthBlocked, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenRevokedKeyUninstalls_ReportsRevokedAutoUninstallCause()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.Persistent,
      allowedUses: null,
      expiration: null,
      friendlyName: "Uninstalling Key",
      revokeAutoUninstalls: true);

    var revoke = await _keyManager.RevokeKey(
      dto.Id, InstallerKeyRevokedReason.Retired, TestActors.User(_creatorId), _tenantId, isTenantAdmin: false);
    Assert.True(revoke.IsSuccess, revoke.Reason);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.RevokedAutoUninstall, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenSecretIsWrong_ReportsInvalidSecretCause()
  {
    var dto = await CreateRevokeSubject("Wrong Secret Key");

    var validateResult = await _keyManager.ValidateKey(dto.Id, "not-the-secret");
    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.InvalidSecret, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenTimeBasedKeyExistsAndExpired_Fails()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.TimeBased,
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
  }

  [Fact]
  public async Task ValidateKey_WhenTimeBasedKeyExistsAndNotExpired_Succeeds()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.TimeBased,
      allowedUses: null,
      expiration: _timeProvider.GetLocalNow().AddHours(1),
      friendlyName: null);

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);

    Assert.True(validateResult.IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WhenTimeBasedKeyExpired_RejectsAndKeepsKey()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.TimeBased,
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
  public async Task ValidateKey_WhenTimeBasedKeyExpired_ReportsExpiredCause()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.TimeBased,
      allowedUses: null,
      expiration: _timeProvider.GetUtcNow().AddHours(1),
      friendlyName: "Expiring Key");

    _timeProvider.Advance(TimeSpan.FromHours(2));

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(validateResult.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.Expired, validateResult);
  }

  [Fact]
  public async Task ValidateKey_WhenUsageBasedKeyRunsOutOfInstalls_ReportsUsesExhaustedCause()
  {
    var dto = await _keyManager.CreateKey(
      tenantId: _tenantId,
      creatorId: _creatorId,
      creatorKind: InstallerKeyCreatorKind.User,
      keyType: InstallerKeyType.UsageBased,
      allowedUses: 1,
      expiration: _timeProvider.GetUtcNow().AddDays(1),
      friendlyName: "One Install Key");

    var first = await _keyManager.ValidateAndConsumeKey(
      dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(first.IsSuccess, first.Reason);

    var second = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(second.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.UsesExhausted, second);
  }

  [Fact]
  public async Task ValidateKey_WhenUsesExhaustedOnAutoDeleteKeyWithOnlyUses_RemovesTheKey()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Unknown,
        allowedUses: 1,
        expiration: null,
        friendlyName: "Auto Delete Uses",
        autoDelete: true);

    var first = await _keyManager.ValidateAndConsumeKey(
      dto.Id, dto.KeySecret, Guid.NewGuid(), cancellationToken: TestContext.Current.CancellationToken);
    Assert.True(first.IsSuccess, first.Reason);

    var second = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.False(second.IsSuccess);
    AssertCause(InstallerKeyRejectionCause.UsesExhausted, second);

    Assert.False((await _keyManager.TryGetKey(dto.Id, _tenantId)).IsSuccess);
  }

  [Fact]
  public async Task ValidateKey_WithIncorrectKeyId_Fails()
  {
    var dto = await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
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
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: "Test Key");

    var validateResult = await _keyManager.ValidateKey(dto.Id, dto.KeySecret);
    Assert.True(validateResult.IsSuccess);
  }

  private static void AssertCause(InstallerKeyRejectionCause expected, HttpResult<AgentInstallerKey> result) =>
    Assert.Equal(
      expected,
      Assert.IsType<InstallerKeyRejectionCause>(result.Extensions![ProblemDetailsExtensionKeys.InstallerKeyRejectionCause]));

  private async Task<InternalDtos.CreateInstallerKeyResponseDto> CreateRevokeSubject(string friendlyName) =>
    await _keyManager.CreateKey(
        tenantId: _tenantId,
        creatorId: _creatorId,
        creatorKind: InstallerKeyCreatorKind.User,
        keyType: InstallerKeyType.Persistent,
        allowedUses: null,
        expiration: null,
        friendlyName: friendlyName);

  // Writes a row the current create path can no longer produce, standing in for one a released version
  // had already saved.
  private async Task SetStoredKeyAsync(Guid keyId, Action<AgentInstallerKey> modify)
  {
    using var scope = _testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var key = await db.AgentInstallerKeys
      .IgnoreQueryFilters()
      .FirstAsync(x => x.Id == keyId, TestContext.Current.CancellationToken);
    modify(key);
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }
}
