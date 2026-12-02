using System.Security.Claims;
using ControlR.Libraries.Shared.Helpers;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Constants;
using ControlR.Web.Server.Extensions.Dtos.Internal;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.Authorization;

namespace ControlR.Web.Server.Services.AgentInstaller;

public interface IAgentInstallerKeyManager
{
  Task<InternalDtos.CreateInstallerKeyResponseDto> CreateKey(
      Guid tenantId,
      Guid creatorId,
      InstallerKeyCreatorKind creatorKind,
      InstallerKeyType keyType,
      uint? allowedUses,
      DateTimeOffset? expiration,
      string? friendlyName,
      bool revokeBlocksAuth = false,
      bool revokeAutoUninstalls = false,
      bool autoDelete = false);
  Task<HttpResult> DeleteKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>> GetAllKeys(Guid tenantId, ClaimsPrincipal user, CancellationToken cancellationToken = default);
  Task<HttpResult<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>> GetKeyUsages(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult> RenameKey(Guid keyId, string friendlyName, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult> RevokeKey(Guid keyId, InstallerKeyRevokedReason reason, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult<AgentInstallerKey>> TryGetKey(Guid keyId, Guid tenantId);
  Task<HttpResult> UnrevokeKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  /// <summary>
  /// Validates the key, consumes a usage if it is valid, and returns the key.
  /// Use this as the final step when creating/updating a device, not for non-consuming checks.
  /// </summary>
  Task<HttpResult<AgentInstallerKey>> ValidateAndConsumeKey(Guid keyId, string keySecret, Guid deviceId, string? remoteIpAddress = null, CancellationToken cancellationToken = default);
  /// <summary>
  /// Validates the key without consuming a usage. Returns the key if valid.
  /// Use this when you need to check key validity before performing other operations.
  /// </summary>
  Task<HttpResult<AgentInstallerKey>> ValidateKey(Guid keyId, string keySecret);
}

public class AgentInstallerKeyManager(
    TimeProvider timeProvider,
    IDbContextFactory<AppDb> dbContextFactory,
    IPasswordHasher<string> passwordHasher,
    IAuthorizationChangeLogFactory changeLogFactory,
    IOptions<AppOptions> appOptions,
    ILogger<AgentInstallerKeyManager> logger,
    IAsyncLock asyncLock,
    IInstallerKeyUninstaller uninstaller,
    IPermissionEvaluator permissionEvaluator,
    IResourceDescriptorFactory resourceFactory) : IAgentInstallerKeyManager
{
  // Enrollment commits its usage row before it writes the device row, so a usage younger than this
  // may still belong to a device that does not reference the key yet.
  private static readonly TimeSpan _enrollmentGracePeriod = TimeSpan.FromMinutes(5);

  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IAsyncLock _asyncLock = asyncLock;
  private readonly IAuthorizationChangeLogFactory _changeLogFactory = changeLogFactory;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<AgentInstallerKeyManager> _logger = logger;
  private readonly IPasswordHasher<string> _passwordHasher = passwordHasher;
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;
  private readonly TimeProvider _timeProvider = timeProvider;
  private readonly IInstallerKeyUninstaller _uninstaller = uninstaller;

  public async Task<InternalDtos.CreateInstallerKeyResponseDto> CreateKey(
      Guid tenantId,
      Guid creatorId,
      InstallerKeyCreatorKind creatorKind,
      InstallerKeyType keyType,
      uint? allowedUses,
      DateTimeOffset? expiration,
      string? friendlyName,
      bool revokeBlocksAuth = false,
      bool revokeAutoUninstalls = false,
      bool autoDelete = false)
  {
    var plaintextKey = RandomGenerator.CreateAccessToken();
    var hashedKey = _passwordHasher.HashPassword(string.Empty, plaintextKey);

    var effectiveExpiration = keyType == InstallerKeyType.UsageBased
      ? _timeProvider.GetUtcNow() + TimeSpan.FromHours(24)
      : expiration;

    var installerKey = new AgentInstallerKey
    {
      TenantId = tenantId,
      CreatorId = creatorId,
      CreatorKind = creatorKind,
      HashedKey = hashedKey,
      KeyType = keyType,
      AllowedUses = allowedUses,
      Expiration = effectiveExpiration,
      FriendlyName = friendlyName,
      RevokeBlocksAuth = revokeBlocksAuth,
      RevokeAutoUninstalls = revokeAutoUninstalls,
      AutoDelete = autoDelete
    };

    await using var db = await _dbContextFactory.CreateDbContextAsync();
    db.AgentInstallerKeys.Add(installerKey);
    await db.SaveChangesAsync();

    return installerKey.ToInternalResponseDto(plaintextKey);
  }

  public async Task<HttpResult> DeleteKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken)
  {
    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canManageAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersWrite, tenantId, cancellationToken);

    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var key = await db.AgentInstallerKeys
        .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId, cancellationToken);

    if (key is null)
    {
      return HttpResult.Fail(HttpResultErrorCode.NotFound, "Key not found");
    }

    if (!canManageAllKeys && key.CreatorId != actor.PrincipalId)
    {
      return HttpResult.Fail(HttpResultErrorCode.Forbidden, "Permission denied");
    }

    var deviceCount = await CountDeviceReferences(db, key);
    if (deviceCount > 0)
    {
      return HttpResult.Fail(
        HttpResultErrorCode.Conflict,
        $"Key is in use by {deviceCount} device{(deviceCount == 1 ? string.Empty : "s")}. Revoke it instead.");
    }

    if (await HasEnrollmentInProgress(db, key, cancellationToken))
    {
      return HttpResult.Fail(
        HttpResultErrorCode.Conflict,
        "Key is currently being used to enroll a device. Revoke it instead.");
    }

    db.AgentInstallerKeys.Remove(key);
    await db.SaveChangesAsync(cancellationToken);

    return HttpResult.Ok();
  }

  public async Task<HttpResult<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>> GetAllKeys(Guid tenantId, ClaimsPrincipal user, CancellationToken cancellationToken)
  {
    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canReadAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersRead, tenantId, cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var query = db.AgentInstallerKeys
        .AsNoTracking()
        .Where(x => x.TenantId == tenantId);

    if (!canReadAllKeys)
    {
      query = query.Where(x => x.CreatorId == actor.PrincipalId);
    }

    var cutoff = GetUsageHistoryCutoff();

    var keyData = await query
        .Select(x => new
        {
            x.Id,
            x.CreatorId,
          CreatorName = db.Users
            .Where(u => u.Id == x.CreatorId)
            .Select(u => u.UserName)
            .FirstOrDefault(),
            x.KeyType,
            x.CreatedAt,
            x.AllowedUses,
            x.Expiration,
            x.FriendlyName,
            x.RevokedAt,
            x.RevokedReason,
            x.RevokeBlocksAuth,
            x.RevokeAutoUninstalls,
            x.AutoDelete,
            UsageCount = db.AgentInstallerKeyUsages.Count(u =>
                u.AgentInstallerKeyId == x.Id &&
                u.TenantId == x.TenantId &&
                (!cutoff.HasValue || u.CreatedAt >= cutoff.Value))
        })
        .ToListAsync(cancellationToken);

      return HttpResult.Ok<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>([.. keyData.Select(x => new InternalDtos.AgentInstallerKeyDto(
        x.Id,
        x.CreatorId,
        x.CreatorName,
        x.KeyType,
        x.CreatedAt,
        x.AllowedUses,
        x.Expiration,
        x.FriendlyName,
        x.UsageCount,
        x.RevokedAt,
        x.RevokedReason,
        RevokeBlocksAuth: x.RevokeBlocksAuth,
        RevokeAutoUninstalls: x.RevokeAutoUninstalls,
        AutoDelete: x.AutoDelete))]);
  }

  public async Task<HttpResult<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>> GetKeyUsages(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken)
  {
    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canReadAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersRead, tenantId, cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var key = await db.AgentInstallerKeys
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId, cancellationToken);

    if (key is null)
    {
      return HttpResult.Fail<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>(HttpResultErrorCode.NotFound, "Key not found");
    }

    if (!canReadAllKeys && key.CreatorId != actor.PrincipalId)
    {
      return HttpResult.Fail<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>(HttpResultErrorCode.Forbidden, "Permission denied");
    }

    var cutoff = GetUsageHistoryCutoff();

    var usages = await db.AgentInstallerKeyUsages
        .AsNoTracking()
        .Where(x => x.AgentInstallerKeyId == keyId && x.TenantId == tenantId)
        .Where(x => !cutoff.HasValue || x.CreatedAt >= cutoff.Value)
        .Select(x => new InternalDtos.AgentInstallerKeyUsageDto(x.Id, x.DeviceId, x.CreatedAt, x.RemoteIpAddress))
      .ToListAsync(cancellationToken);

    return HttpResult.Ok<IReadOnlyList<InternalDtos.AgentInstallerKeyUsageDto>>(usages);
  }

  public async Task<HttpResult> RenameKey(Guid keyId, string friendlyName, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken)
  {
    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canManageAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersWrite, tenantId, cancellationToken);

    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var key = await db.AgentInstallerKeys
        .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId, cancellationToken);

    if (key is null)
    {
      return HttpResult.Fail(HttpResultErrorCode.NotFound, "Key not found");
    }

    if (!canManageAllKeys && key.CreatorId != actor.PrincipalId)
    {
      return HttpResult.Fail(HttpResultErrorCode.Forbidden, "Permission denied");
    }

    key.FriendlyName = friendlyName;
    await db.SaveChangesAsync(cancellationToken);

    return HttpResult.Ok();
  }

  public async Task<HttpResult> RevokeKey(
    Guid keyId,
    InstallerKeyRevokedReason reason,
    ClaimsPrincipal user,
    Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!Enum.IsDefined(reason))
    {
      return HttpResult.Fail(
        HttpResultErrorCode.ValidationFailed,
        "Reason is not a valid installer key revoked reason.");
    }

    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canManageAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersWrite, tenantId, cancellationToken);

    // The boundary enrollment uses, so a second revoke waits and finds the key already revoked
    // instead of writing another audit row or commanding the uninstall again.
    var uninstalls = false;

    await using (var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), cancellationToken))
    {
      await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
      var key = await db.AgentInstallerKeys
          .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId, cancellationToken);

      if (key is null)
      {
        return HttpResult.Fail(HttpResultErrorCode.NotFound, "Key not found");
      }

      if (!canManageAllKeys && key.CreatorId != actor.PrincipalId)
      {
        return HttpResult.Fail(HttpResultErrorCode.Forbidden, "Permission denied");
      }

      if (key.RevokedAt is not null)
      {
        // The recorded revoke stands, and one that commanded no uninstall cannot be escalated in
        // place. Refusing tells the caller the uninstall they asked for did not happen.
        return reason == InstallerKeyRevokedReason.Compromised && !InstallerKeyRevocationPolicy.Uninstalls(key)
          ? HttpResult.Fail(
            HttpResultErrorCode.Conflict,
            "Key is already revoked without an uninstall. Unrevoke it, then revoke it again as compromised.")
          : HttpResult.Ok();
      }

      key.RevokedAt = _timeProvider.GetUtcNow();
      key.RevokedReason = reason;

      db.AuthorizationChangeLogs.Add(_changeLogFactory.Create(
        AuthorizationChangeLogActions.InstallerKeyRevoked,
        actor,
        AuthorizationChangeLogTargetTypes.AgentInstallerKey,
        key.Id,
        key.TenantId,
        before: new InstallerKeySnapshot(key.FriendlyName, key.KeyType, null, null,
          RevokeBlocksAuth: key.RevokeBlocksAuth,
          RevokeAutoUninstalls: key.RevokeAutoUninstalls),
        after: new InstallerKeySnapshot(key.FriendlyName, key.KeyType, reason, key.RevokedAt,
          RevokeBlocksAuth: key.RevokeBlocksAuth,
          RevokeAutoUninstalls: key.RevokeAutoUninstalls)));

      await db.SaveChangesAsync(cancellationToken);

      uninstalls = InstallerKeyRevocationPolicy.Uninstalls(key);
    }

    if (uninstalls)
    {
      // The revoke is committed, so a failed broadcast must not fail the request. The handshake guard
      // refuses the agent's next connect either way.
      try
      {
        await _uninstaller.UninstallOnlineDevices(keyId, tenantId, cancellationToken);
      }
      catch (Exception ex)
      {
        _logger.LogWarning(
          ex,
          "Revoked installer key {KeyId} but could not command the uninstall for its online devices.",
          keyId);
      }
    }

    return HttpResult.Ok();
  }

  public async Task<HttpResult<AgentInstallerKey>> TryGetKey(Guid keyId, Guid tenantId)
  {
    if (keyId == Guid.Empty)
    {
      return HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.BadRequest, "Key ID is empty");
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync();
    var storedKey = await db.AgentInstallerKeys
        .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId);

    if (storedKey is null)
    {
      return HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.NotFound, "Key not found");
    }

    return HttpResult.Ok(storedKey);
  }

  public async Task<HttpResult> UnrevokeKey(
    Guid keyId,
    ClaimsPrincipal user,
    Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canManageAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersWrite, tenantId, cancellationToken);

    // Shares the revoke boundary, so an unrevoke cannot clear a revoke that is still being written.
    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var key = await db.AgentInstallerKeys
      .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId, cancellationToken);

    if (key is null)
    {
      return HttpResult.Fail(HttpResultErrorCode.NotFound, "Key not found");
    }

    if (!canManageAllKeys && key.CreatorId != actor.PrincipalId)
    {
      return HttpResult.Fail(HttpResultErrorCode.Forbidden, "Permission denied");
    }

    if (key.RevokedAt is null)
    {
      return HttpResult.Ok();
    }

    // Uninstall commands cannot be recalled, so a revoke that sent them stays final.
    if (InstallerKeyRevocationPolicy.Uninstalls(key))
    {
      return HttpResult.Fail(
        HttpResultErrorCode.Conflict,
        "A revocation that commanded an uninstall cannot be undone.");
    }

    db.AuthorizationChangeLogs.Add(_changeLogFactory.Create(
      AuthorizationChangeLogActions.InstallerKeyUnrevoked,
      actor,
      AuthorizationChangeLogTargetTypes.AgentInstallerKey,
      key.Id,
      key.TenantId,
      before: new InstallerKeySnapshot(key.FriendlyName, key.KeyType, key.RevokedReason, key.RevokedAt,
        RevokeBlocksAuth: key.RevokeBlocksAuth,
        RevokeAutoUninstalls: key.RevokeAutoUninstalls),
      after: new InstallerKeySnapshot(key.FriendlyName, key.KeyType, null, null,
        RevokeBlocksAuth: key.RevokeBlocksAuth,
        RevokeAutoUninstalls: key.RevokeAutoUninstalls)));

    key.RevokedAt = null;
    key.RevokedReason = null;
    await db.SaveChangesAsync(cancellationToken);

    return HttpResult.Ok();
  }

  public async Task<HttpResult<AgentInstallerKey>> ValidateAndConsumeKey(
    Guid keyId,
    string keySecret,
    Guid deviceId,
    string? remoteIpAddress = null,
    CancellationToken cancellationToken = default)
  {
    // Serialize the read-usage-count-then-consume sequence per key so a usage-based key can
    // never be consumed more than its AllowedUses under concurrent requests on a single server
    // instance. The wait honors the caller's token so a disconnected client can abandon it.
    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), cancellationToken);

    var result = await ValidateKeyImpl(keyId, keySecret, consumeUsage: true, deviceId, remoteIpAddress);
    if (!result.IsSuccess)
    {
      _logger.LogError("Installer key validation and consume failed.  Key ID: {KeyId}", keyId);
    }

    return result;
  }

  public async Task<HttpResult<AgentInstallerKey>> ValidateKey(Guid keyId, string keySecret)
  {
    // A failed check can remove the key, so it shares the consume boundary to keep that removal
    // from landing between another request's committed usage and its device row.
    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), CancellationToken.None);

    var result = await ValidateKeyImpl(keyId, keySecret, consumeUsage: false, deviceId: null, remoteIpAddress: null);
    if (!result.IsSuccess)
    {
      _logger.LogError("Installer key validation failed.  Key ID: {KeyId}", keyId);
    }

    return result;
  }

  private static async Task<int> CountDeviceReferences(AppDb db, AgentInstallerKey key) =>
    await db.Devices.CountAsync(x => x.AgentInstallerKeyId == key.Id && x.TenantId == key.TenantId);

  // A usage-based key inside its window that ran out of installs is exhausted; anything else that
  // failed the validity check failed on time, including a usage-based key that never carried one.
  private static InstallerKeyRejectionCause GetInvalidityCause(AgentInstallerKey key, int usageCount, DateTimeOffset now) =>
    key.KeyType == InstallerKeyType.UsageBased &&
    key.Expiration.HasValue && key.Expiration.Value >= now &&
    usageCount >= key.AllowedUses
      ? InstallerKeyRejectionCause.UsesExhausted
      : InstallerKeyRejectionCause.Expired;

  private static bool IsExpired(
    InstallerKeyType keyType,
    DateTimeOffset? expiration,
    uint? allowedUses,
    int usageCount,
    DateTimeOffset now)
  {
    return keyType switch
    {
      InstallerKeyType.TimeBased => !expiration.HasValue || expiration.Value < now,
      InstallerKeyType.UsageBased => !expiration.HasValue || expiration.Value < now || usageCount >= allowedUses,
      _ => false
    };
  }

  private static HttpResult<AgentInstallerKey> Refuse(
    HttpResultErrorCode errorCode,
    InstallerKeyRejectionCause cause,
    string reason) =>
    HttpResult.Fail<AgentInstallerKey>(
      errorCode,
      reason,
      new Dictionary<string, object?> { [ProblemDetailsExtensionKeys.InstallerKeyRejectionCause] = cause });

  // Enrollment never removes the key. The device row that will reference it is written after this
  // save, so any reference count taken here misses it.
  private async Task AddUsage(
    AppDb db,
    AgentInstallerKey installerKey,
    Guid? deviceId,
    string? remoteIpAddress)
  {
    db.AgentInstallerKeyUsages.Add(new AgentInstallerKeyUsage
    {
      AgentInstallerKeyId = installerKey.Id,
      CreatedAt = _timeProvider.GetUtcNow(),
      TenantId = installerKey.TenantId,
      DeviceId = deviceId ?? Guid.Empty,
      RemoteIpAddress = remoteIpAddress
    });

    await db.SaveChangesAsync();
  }

  // Server principals reach every key by definition of their cross-tenant access mode. A tenant
  // principal needs the matching others permission, evaluated against the resolved tenant.
  private async Task<bool> CanAccessAllKeys(
    PrincipalDescriptor actor,
    string permissionName,
    Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (actor.PrincipalType == PrincipalType.ServerServiceAccount)
    {
      return true;
    }

    var result = await _permissionEvaluator.Evaluate(actor, permissionName, _resourceFactory.CreateTenant(tenantId), cancellationToken);
    return result.Allowed;
  }

  private DateTimeOffset? GetUsageHistoryCutoff()
  {
    var historyDays = _appOptions.Value.AgentInstallerKeyHistoryDays;
    if (historyDays <= 0)
    {
      return null;
    }

    return _timeProvider.GetUtcNow() - TimeSpan.FromDays(historyDays);
  }

  private async Task<bool> HasEnrollmentInProgress(
    AppDb db,
    AgentInstallerKey key,
    CancellationToken cancellationToken)
  {
    var cutoff = _timeProvider.GetUtcNow() - _enrollmentGracePeriod;

    return await db.AgentInstallerKeyUsages
      .IgnoreQueryFilters()
      .AnyAsync(x =>
        x.AgentInstallerKeyId == key.Id &&
        x.TenantId == key.TenantId &&
        x.CreatedAt > cutoff &&
        !db.Devices.IgnoreQueryFilters().Any(d =>
          d.Id == x.DeviceId &&
          d.AgentInstallerKeyId == key.Id &&
          d.TenantId == key.TenantId),
        cancellationToken);
  }

  private async Task<HttpResult<AgentInstallerKey>> ValidateKeyImpl(
    Guid keyId,
    string keySecret,
    bool consumeUsage,
    Guid? deviceId,
    string? remoteIpAddress)
  {
    if (keyId == Guid.Empty)
    {
      return Refuse(HttpResultErrorCode.BadRequest, InstallerKeyRejectionCause.UnknownKey, "Key ID is empty");
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync();
    var installerKey = await db.AgentInstallerKeys
      .FirstOrDefaultAsync(x => x.Id == keyId);

    if (installerKey is null)
    {
      return Refuse(HttpResultErrorCode.NotFound, InstallerKeyRejectionCause.UnknownKey, "Key not found");
    }

    var hashResult = _passwordHasher.VerifyHashedPassword(string.Empty, installerKey.HashedKey, keySecret);
    if (hashResult != PasswordVerificationResult.Success)
    {
      return Refuse(HttpResultErrorCode.Unauthorized, InstallerKeyRejectionCause.InvalidSecret, "Invalid key secret");
    }

    if (installerKey.RevokedAt is not null)
    {
      // The install prompt has to distinguish "your admin retired this key" from "this key is being
      // wiped off the machines that installed it", which is the only difference the operator can act on.
      return InstallerKeyRevocationPolicy.Uninstalls(installerKey)
        ? Refuse(HttpResultErrorCode.Forbidden, InstallerKeyRejectionCause.RevokedAutoUninstall, "Key has been revoked and its agents are being uninstalled")
        : Refuse(HttpResultErrorCode.Forbidden, InstallerKeyRejectionCause.RevokedAuthBlocked, "Key has been revoked");
    }

    var now = _timeProvider.GetUtcNow();

    var usageCount = 0;
    if (installerKey.KeyType == InstallerKeyType.UsageBased)
    {
      usageCount = await db.AgentInstallerKeyUsages
          .CountAsync(u => u.AgentInstallerKeyId == keyId);
    }

    var isValid = installerKey.KeyType switch
    {
      InstallerKeyType.Persistent => true,
      InstallerKeyType.UsageBased =>
        !IsExpired(installerKey.KeyType, installerKey.Expiration, installerKey.AllowedUses, usageCount, now) &&
        installerKey.Expiration.HasValue && installerKey.Expiration.Value >= now,
      InstallerKeyType.TimeBased => installerKey.Expiration.HasValue && installerKey.Expiration.Value >= now,
      _ => false
    };

    if (!isValid)
    {
      var cause = GetInvalidityCause(installerKey, usageCount, now);

      // A key that installed devices keeps its row so revocation can still reach them.
      if ((installerKey.KeyType == InstallerKeyType.TimeBased ||
          installerKey.KeyType == InstallerKeyType.UsageBased) &&
          installerKey.AutoDelete &&
          await CountDeviceReferences(db, installerKey) == 0 &&
          !await db.AgentInstallerKeyUsages.AnyAsync(
            u => u.AgentInstallerKeyId == keyId && u.CreatedAt > now - _enrollmentGracePeriod))
      {
        db.AgentInstallerKeys.Remove(installerKey);
        try
        {
          await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
          // Either another remover deleted the row first, so the delete matched nothing, or an
          // enrollment linked a device between the count above and this delete, so the foreign key
          // refused it. The key is already invalid either way, so the refusal below is the answer.
          _logger.LogWarning(
            ex,
            "Could not remove expired installer key {KeyId} during validation. It was likely claimed by a concurrent request.",
            installerKey.Id);
        }
      }

      return cause == InstallerKeyRejectionCause.UsesExhausted
        ? Refuse(HttpResultErrorCode.BadRequest, cause, "Key has no allowed installs remaining")
        : Refuse(HttpResultErrorCode.BadRequest, cause, "Key has expired");
    }

    if (consumeUsage)
    {
      await AddUsage(db, installerKey, deviceId, remoteIpAddress);
    }

    return HttpResult.Ok(installerKey);
  }
}
