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
  /// <summary>
  /// Records one use of an already validated key against the device that enrolled with it, on the
  /// supplied context. The caller owns the context and must already hold the installer-key lock.
  /// </summary>
  Task<HttpResult> ConsumeKey(
    AppDb db,
    AgentInstallerKey key,
    Guid deviceId,
    string? deviceName,
    string? deviceAlias,
    string? remoteIpAddress,
    CancellationToken cancellationToken);
  Task<InternalDtos.CreateInstallerKeyResponseDto> CreateKey(
      Guid tenantId,
      Guid creatorId,
      InstallerKeyCreatorKind creatorKind,
      uint? allowedUses,
      DateTimeOffset? expiration,
      string? friendlyName,
      bool revokeBlocksAuth = false,
      bool revokeAutoUninstalls = false,
      bool autoDelete = false);
  Task<HttpResult> DeleteKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>> GetAllKeys(Guid tenantId, ClaimsPrincipal user, CancellationToken cancellationToken = default);
  Task<HttpResult<InternalDtos.AgentInstallerKeyUsagesDto>> GetKeyUsages(Guid keyId, ClaimsPrincipal user, Guid tenantId, int page = 0, int pageSize = 50, string? search = null, CancellationToken cancellationToken = default);

  /// <summary>
  /// Records that a device already holding this key's seat presented it again, without claiming an
  /// install. The caller must already hold the installer-key lock.
  /// </summary>
  Task RecordReenroll(AppDb db, AgentInstallerKey key, Guid deviceId, string? deviceName, string? deviceAlias, string? remoteIpAddress, CancellationToken cancellationToken);
  Task<HttpResult> RenameKey(Guid keyId, string friendlyName, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult> RevokeKey(Guid keyId, InstallerKeyRevokedReason reason, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);
  Task<HttpResult<AgentInstallerKey>> TryGetKey(Guid keyId, Guid tenantId);
  Task<HttpResult> UnrevokeKey(Guid keyId, ClaimsPrincipal user, Guid tenantId, CancellationToken cancellationToken = default);

  /// <summary>
  /// Validates the key on the supplied context, which the caller owns and may have a transaction
  /// open on. The caller must already hold the installer-key lock.
  /// </summary>
  Task<HttpResult<AgentInstallerKey>> ValidateKey(AppDb db, Guid keyId, string keySecret, Guid deviceId, CancellationToken cancellationToken);

  /// <summary>
  /// Validates the key without consuming a usage. Pass the enrolling device id so a device this key
  /// already installed is not refused by the install limit or expiry.
  /// </summary>
  Task<HttpResult<AgentInstallerKey>> ValidateKey(Guid keyId, string keySecret, Guid? deviceId = null);
}

public class AgentInstallerKeyManager(
    TimeProvider timeProvider,
    IDbContextFactory<AppDb> dbContextFactory,
    IPasswordHasher<string> passwordHasher,
    IAuditLogFactory changeLogFactory,
    IOptions<AppOptions> appOptions,
    ILogger<AgentInstallerKeyManager> logger,
    IAsyncLock asyncLock,
    IInstallerKeyUninstaller uninstaller,
    IPermissionEvaluator permissionEvaluator,
    IResourceDescriptorFactory resourceFactory) : IAgentInstallerKeyManager
{
  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IAsyncLock _asyncLock = asyncLock;
  private readonly IAuditLogFactory _changeLogFactory = changeLogFactory;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<AgentInstallerKeyManager> _logger = logger;
  private readonly IPasswordHasher<string> _passwordHasher = passwordHasher;
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;
  private readonly TimeProvider _timeProvider = timeProvider;
  private readonly IInstallerKeyUninstaller _uninstaller = uninstaller;

  public async Task<HttpResult> ConsumeKey(
    AppDb db,
    AgentInstallerKey key,
    Guid deviceId,
    string? deviceName,
    string? deviceAlias,
    string? remoteIpAddress,
    CancellationToken cancellationToken)
  {
    // Claim one install atomically. The predicate enforces the allowance in the database, so two
    // server instances cannot both spend the last use. A key with no install limit always claims.
    var claimed = await db.AgentInstallerKeys
      .Where(k => k.Id == key.Id && (k.AllowedUses == null || k.UsedCount < k.AllowedUses))
      .ExecuteUpdateCompat(
        db,
        query => query.ExecuteUpdateAsync(
          setters => setters.SetProperty(k => k.UsedCount, k => k.UsedCount + 1),
          cancellationToken),
        k => k.UsedCount++,
        cancellationToken);

    if (claimed == 0)
    {
      // The tracked key predates the claim, so read the stored count to name the refusal correctly.
      // A null means the row is gone, which is a different answer from a spent or expired key.
      var usedCount = await db.AgentInstallerKeys
        .Where(k => k.Id == key.Id)
        .Select(k => (int?)k.UsedCount)
        .FirstOrDefaultAsync(cancellationToken);

      return usedCount is null
        ? HttpResult.Fail(HttpResultErrorCode.NotFound, "Key not found")
        : HttpResult.Fail(HttpResultErrorCode.BadRequest, GetInvalidityReason(key, usedCount.Value));
    }

    await AddUsage(db, key, deviceId, deviceName, deviceAlias, remoteIpAddress, cancellationToken);

    return HttpResult.Ok();
  }

  public async Task<InternalDtos.CreateInstallerKeyResponseDto> CreateKey(
      Guid tenantId,
      Guid creatorId,
      InstallerKeyCreatorKind creatorKind,
      uint? allowedUses,
      DateTimeOffset? expiration,
      string? friendlyName,
      bool revokeBlocksAuth = false,
      bool revokeAutoUninstalls = false,
      bool autoDelete = false)
  {
    var plaintextKey = RandomGenerator.CreateAccessToken();
    var hashedKey = _passwordHasher.HashPassword(string.Empty, plaintextKey);

    var installerKey = new AgentInstallerKey
    {
      TenantId = tenantId,
      CreatorId = creatorId,
      CreatorKind = creatorKind,
      HashedKey = hashedKey,
      AllowedUses = allowedUses,
      Expiration = expiration,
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

    var deviceCount = await CountDeviceReferences(db, key, cancellationToken);
    if (deviceCount > 0)
    {
      return HttpResult.Fail(HttpResultErrorCode.Conflict, DescribeBlockedDelete(deviceCount, CanRevoke(key, _timeProvider.GetUtcNow())));
    }

    db.AgentInstallerKeys.Remove(key);

    try
    {
      await db.SaveChangesAsync(cancellationToken);
    }
    catch (DbUpdateException ex) when (ex.IsForeignKeyViolation())
    {
      // A device row written by an enrollment that did not wait for this lock took the reference
      // after the count above, and the database refused the delete. Report it the way that count does.
      _logger.LogWarning(ex, "Installer key {KeyId} could not be deleted because a device references it.", keyId);

      var conflictingDevices = await db.Devices
        .IgnoreQueryFilters()
        .CountAsync(x => x.AgentInstallerKeyId == key.Id, cancellationToken);

      return HttpResult.Fail(HttpResultErrorCode.Conflict, DescribeBlockedDelete(conflictingDevices, CanRevoke(key, _timeProvider.GetUtcNow())));
    }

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

    var now = _timeProvider.GetUtcNow();

    var keyData = await query
        .Select(x => new KeyRow(
            x.Id,
            x.CreatorId,
            db.Users
              .Where(u => u.Id == x.CreatorId)
              .Select(u => u.UserName)
              .FirstOrDefault(),
            x.CreatedAt,
            x.AllowedUses,
            x.Expiration,
            x.FriendlyName,
            x.RevokedAt,
            x.RevokedReason,
            x.RevokeBlocksAuth,
            x.RevokeAutoUninstalls,
            x.AutoDelete,
            x.UsedCount,
            db.Devices.Count(d =>
                d.AgentInstallerKeyId == x.Id &&
                d.TenantId == x.TenantId)))
        .ToListAsync(cancellationToken);

      return HttpResult.Ok<IReadOnlyList<InternalDtos.AgentInstallerKeyDto>>([.. keyData.Select(x => new InternalDtos.AgentInstallerKeyDto(
        x.Id,
        x.CreatorId,
        x.CreatorName,
        x.AllowedUses.HasValue || x.Expiration.HasValue ? InstallerKeyType.Limited : InstallerKeyType.Persistent,
        x.CreatedAt,
        x.AllowedUses,
        x.Expiration,
        x.FriendlyName,
        x.UsageCount,
        x.RevokedAt,
        x.RevokedReason,
        RevokeBlocksAuth: x.RevokeBlocksAuth,
        RevokeAutoUninstalls: x.RevokeAutoUninstalls,
        AutoDelete: x.AutoDelete,
        DeviceCount: x.DeviceCount,
        Status: GetStatus(x, now),
        CanDelete: x.DeviceCount == 0,
        DeleteBlockedReason: GetDeleteBlockedReason(x.DeviceCount, CanRevoke(x, now)),
        CanRestore: CanRestore(x, now)))]);
  }

  public async Task<HttpResult<InternalDtos.AgentInstallerKeyUsagesDto>> GetKeyUsages(Guid keyId, ClaimsPrincipal user, Guid tenantId, int page = 0, int pageSize = 50, string? search = null, CancellationToken cancellationToken = default)
  {
    if (user.ToPrincipalDescriptor() is not { } actor)
    {
      return HttpResult.Fail<InternalDtos.AgentInstallerKeyUsagesDto>(HttpResultErrorCode.Unauthorized, "Caller is not authenticated");
    }

    var canReadAllKeys = await CanAccessAllKeys(actor, PermissionNames.InstallerKeyOthersRead, tenantId, cancellationToken);

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var key = await db.AgentInstallerKeys
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == keyId && x.TenantId == tenantId, cancellationToken);

    if (key is null)
    {
      return HttpResult.Fail<InternalDtos.AgentInstallerKeyUsagesDto>(HttpResultErrorCode.NotFound, "Key not found");
    }

    if (!canReadAllKeys && key.CreatorId != actor.PrincipalId)
    {
      return HttpResult.Fail<InternalDtos.AgentInstallerKeyUsagesDto>(HttpResultErrorCode.Forbidden, "Permission denied");
    }

    // Usage rows are history, not the install count, so the retention window applies to every key.
    var cutoff = GetUsageHistoryCutoff();

    var usagesQuery = db.AgentInstallerKeyUsages
        .AsNoTracking()
        .Where(x => x.AgentInstallerKeyId == keyId && x.TenantId == tenantId)
        .Where(x => !cutoff.HasValue || x.CreatedAt >= cutoff.Value)
        .LeftJoin(
            db.Devices.Where(d => d.TenantId == tenantId),
            usage => usage.DeviceId,
            device => device.Id,
            (usage, device) => new { Usage = usage, Device = device });

    if (!string.IsNullOrWhiteSpace(search))
    {
      var term = search.Trim();
      if (db.Database.IsRelational())
      {
        var pattern = $"%{term.EscapeLikePattern()}%";
        usagesQuery = usagesQuery.Where(x =>
          EF.Functions.ILike(x.Device!.Name ?? x.Usage.DeviceName ?? string.Empty, pattern, PostgresQueryHelper.LikeEscapeCharacter) ||
          EF.Functions.ILike(x.Device!.Alias ?? x.Usage.DeviceAlias ?? string.Empty, pattern, PostgresQueryHelper.LikeEscapeCharacter));
      }
      else
      {
        usagesQuery = usagesQuery.Where(x =>
          (x.Device!.Name ?? x.Usage.DeviceName ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
          (x.Device!.Alias ?? x.Usage.DeviceAlias ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
      }
    }

    var totalItems = await usagesQuery.CountAsync(cancellationToken);

    var usages = await usagesQuery
        .OrderByDescending(x => x.Usage.CreatedAt)
        .ThenByDescending(x => x.Usage.Id)
        .Skip(page * pageSize)
        .Take(pageSize)
        .Select(x => new InternalDtos.AgentInstallerKeyUsageDto(
            x.Usage.Id,
            x.Usage.DeviceId,
            // A device that still exists reports its current name. One that was deleted falls
            // back to what it was called when it enrolled.
            x.Device!.Name ?? x.Usage.DeviceName,
            x.Device!.Alias ?? x.Usage.DeviceAlias,
            x.Usage.CreatedAt,
            x.Usage.RemoteIpAddress))
        .ToListAsync(cancellationToken);

    return HttpResult.Ok(new InternalDtos.AgentInstallerKeyUsagesDto(
      usages,
      cutoff.HasValue ? _appOptions.Value.AgentInstallerKeyHistoryDays : null,
      page,
      pageSize,
      totalItems));
  }

  public async Task RecordReenroll(
    AppDb db,
    AgentInstallerKey key,
    Guid deviceId,
    string? deviceName,
    string? deviceAlias,
    string? remoteIpAddress,
    CancellationToken cancellationToken)
  {
    // A repeat presentation is still a use of the credential, and the install IP is what an operator
    // investigates after a key leaks. Only the allowance is left untouched.
    await AddUsage(db, key, deviceId, deviceName, deviceAlias, remoteIpAddress, cancellationToken);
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

    // The sweep runs after the lock releases, so the flag carries that decision; a repeat revoke that
    // is not an escalation leaves it false and commands nothing a second time.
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
        if (reason != InstallerKeyRevokedReason.Compromised || InstallerKeyRevocationPolicy.Uninstalls(key))
        {
          // The recorded revoke stands: a repeat with the same or a lesser reason, or one whose uninstall
          // the key's own policy already commands, changes nothing.
          return HttpResult.Ok();
        }

        // Escalating to Compromised updates the reason in place and commands the uninstall the first
        // revoke could not, keeping the original revoke time as the record of when the key stopped working.
        var previousReason = key.RevokedReason;
        var previousRevokedAt = key.RevokedAt;

        key.RevokedReason = reason;

        db.AuditLogs.Add(_changeLogFactory.Create(
          AuditLogActions.InstallerKeyRevoked,
          actor,
          AuditLogTargetTypes.AgentInstallerKey,
          key.Id,
          key.TenantId,
          before: new InstallerKeySnapshot(key.FriendlyName, key.KeyType, previousReason, previousRevokedAt,
            RevokeBlocksAuth: key.RevokeBlocksAuth,
            RevokeAutoUninstalls: key.RevokeAutoUninstalls),
          after: new InstallerKeySnapshot(key.FriendlyName, key.KeyType, reason, key.RevokedAt,
            RevokeBlocksAuth: key.RevokeBlocksAuth,
            RevokeAutoUninstalls: key.RevokeAutoUninstalls)));

        await db.SaveChangesAsync(cancellationToken);

        uninstalls = InstallerKeyRevocationPolicy.Uninstalls(key);
      }
      else
      {
        key.RevokedAt = _timeProvider.GetUtcNow();
        key.RevokedReason = reason;

        db.AuditLogs.Add(_changeLogFactory.Create(
          AuditLogActions.InstallerKeyRevoked,
          actor,
          AuditLogTargetTypes.AgentInstallerKey,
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
    }

    if (uninstalls)
    {
      // The revoke is committed, so a failed broadcast must not fail the request. The handshake guard
      // refuses the agent's next connect either way. The sweep detaches from the request token so a client
      // disconnect cannot kill it mid-way and leave devices installed with a revoked key.
      try
      {
        await _uninstaller.UninstallOnlineDevices(keyId, tenantId, CancellationToken.None);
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

    // A spent or expired key cannot install again, so restoring it would reactivate a dead row.
    if (!IsValid(key, key.UsedCount, _timeProvider.GetUtcNow()))
    {
      return HttpResult.Fail(
        HttpResultErrorCode.Conflict,
        "An expired or spent key cannot be restored. Delete it instead.");
    }

    db.AuditLogs.Add(_changeLogFactory.Create(
      AuditLogActions.InstallerKeyUnrevoked,
      actor,
      AuditLogTargetTypes.AgentInstallerKey,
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

  public async Task<HttpResult<AgentInstallerKey>> ValidateKey(Guid keyId, string keySecret, Guid? deviceId = null)
  {
    // A failed check can remove the key, so it shares the consume boundary to keep that removal
    // from landing between another request's committed usage and its device row.
    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(keyId), CancellationToken.None);

    await using var db = await _dbContextFactory.CreateDbContextAsync();

    var result = await ValidateKeyImpl(
      db,
      keyId,
      keySecret,
      autoDeleteWhenInvalid: true,
      deviceId,
      CancellationToken.None);

    if (!result.IsSuccess)
    {
      _logger.LogError("Installer key validation failed.  Key ID: {KeyId}", keyId);
    }

    return result;
  }

  public async Task<HttpResult<AgentInstallerKey>> ValidateKey(
    AppDb db,
    Guid keyId,
    string keySecret,
    Guid deviceId,
    CancellationToken cancellationToken)
  {
    // No auto-delete here. The caller rolls this context back when validation fails, and the
    // non-consuming check that runs before this one is what removes a spent key.
    var result = await ValidateKeyImpl(
      db,
      keyId,
      keySecret,
      autoDeleteWhenInvalid: false,
      deviceId,
      cancellationToken);

    if (!result.IsSuccess)
    {
      _logger.LogError("Installer key validation failed.  Key ID: {KeyId}", keyId);
    }

    return result;
  }

  private static bool CanRestore(KeyRow row, DateTimeOffset now) =>
    row.RevokedAt is not null &&
    !InstallerKeyRevocationPolicy.Uninstalls(row.RevokeAutoUninstalls, row.RevokedReason) &&
    IsValid(row.AllowedUses, row.Expiration, row.UsageCount, now);

  private static bool CanRevoke(KeyRow row, DateTimeOffset now) =>
    GetStatus(row, now) == InstallerKeyStatus.Active;

  private static bool CanRevoke(AgentInstallerKey key, DateTimeOffset now) =>
    key.RevokedAt is null && IsValid(key, key.UsedCount, now);

  private static async Task<int> CountDeviceReferences(AppDb db, AgentInstallerKey key, CancellationToken cancellationToken) =>
    await db.Devices.CountAsync(x => x.AgentInstallerKeyId == key.Id && x.TenantId == key.TenantId, cancellationToken);

  private static string DescribeBlockedDelete(int deviceCount, bool canRevoke) =>
    $"Key is in use by {deviceCount} device{(deviceCount == 1 ? string.Empty : "s")}"
    + (canRevoke ? ". Revoke it instead." : " and cannot be deleted.");

  private static string? GetDeleteBlockedReason(int deviceCount, bool canRevoke) =>
    deviceCount == 0 ? null : DescribeBlockedDelete(deviceCount, canRevoke);

  // A key that ran out of installs is exhausted whether or not its window has also closed.
  private static string GetInvalidityReason(AgentInstallerKey key, int usageCount) =>
    key.AllowedUses.HasValue && usageCount >= key.AllowedUses.Value
      ? "Key has no allowed installs remaining"
      : "Key has expired";

  private static InstallerKeyStatus GetStatus(KeyRow row, DateTimeOffset now)
  {
    if (row.RevokedAt is not null)
    {
      return InstallerKeyRevocationPolicy.Uninstalls(row.RevokeAutoUninstalls, row.RevokedReason)
        ? InstallerKeyStatus.AutoUninstalls
        : InstallerKeyStatus.Revoked;
    }

    if (row.AllowedUses is { } allowedUses && row.UsageCount >= allowedUses)
    {
      return InstallerKeyStatus.Exhausted;
    }

    return row.Expiration is { } expiration && expiration < now
      ? InstallerKeyStatus.Expired
      : InstallerKeyStatus.Active;
  }

  private static bool IsValid(AgentInstallerKey key, int usageCount, DateTimeOffset now) =>
    IsValid(key.AllowedUses, key.Expiration, usageCount, now);

  private static bool IsValid(uint? allowedUses, DateTimeOffset? expiration, int usageCount, DateTimeOffset now) =>
    (!expiration.HasValue || expiration.Value >= now) &&
    (!allowedUses.HasValue || usageCount < allowedUses.Value);

  private async Task AddUsage(
    AppDb db,
    AgentInstallerKey installerKey,
    Guid deviceId,
    string? deviceName,
    string? deviceAlias,
    string? remoteIpAddress,
    CancellationToken cancellationToken)
  {
    db.AgentInstallerKeyUsages.Add(new AgentInstallerKeyUsage
    {
      AgentInstallerKeyId = installerKey.Id,
      CreatedAt = _timeProvider.GetUtcNow(),
      TenantId = installerKey.TenantId,
      DeviceId = deviceId,
      DeviceName = deviceName,
      DeviceAlias = deviceAlias,
      RemoteIpAddress = remoteIpAddress
    });

    await db.SaveChangesAsync(cancellationToken);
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

  private async Task<HttpResult<AgentInstallerKey>> ValidateKeyImpl(
    AppDb db,
    Guid keyId,
    string keySecret,
    bool autoDeleteWhenInvalid,
    Guid? deviceId,
    CancellationToken cancellationToken)
  {
    if (keyId == Guid.Empty)
    {
      return HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.BadRequest, "Key ID is empty");
    }

    var installerKey = await db.AgentInstallerKeys
      .FirstOrDefaultAsync(x => x.Id == keyId, cancellationToken);

    if (installerKey is null)
    {
      return HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.NotFound, "Key not found");
    }

    var hashResult = _passwordHasher.VerifyHashedPassword(string.Empty, installerKey.HashedKey, keySecret);
    if (hashResult != PasswordVerificationResult.Success)
    {
      return HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.Unauthorized, "Invalid key secret");
    }

    if (installerKey.RevokedAt is not null)
    {
      // The operator needs to know whether the agents installed with this key are being wiped.
      return InstallerKeyRevocationPolicy.Uninstalls(installerKey)
        ? HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.Forbidden, "Key has been revoked and its agents are being uninstalled")
        : HttpResult.Fail<AgentInstallerKey>(HttpResultErrorCode.Forbidden, "Key has been revoked");
    }

    // A device this key already installed skips the limits, so re-running the installer on that
    // machine is not refused by a spent or expired key. Every caller that knows the device id passes
    // it, including the endpoint's pre-check, or the refusal lands before enrollment is reached.
    if (deviceId is { } enrolledDeviceId &&
        await db.Devices
          .IgnoreQueryFilters()
          .AnyAsync(x => x.Id == enrolledDeviceId && x.AgentInstallerKeyId == keyId, cancellationToken))
    {
      return HttpResult.Ok(installerKey);
    }

    var now = _timeProvider.GetUtcNow();

    if (!IsValid(installerKey, installerKey.UsedCount, now))
    {
      // A row that installed devices keeps itself so revocation can still reach those devices.
      // Enrollment commits the usage row and the device row together, so a reference count of zero
      // here means no enrollment is still on its way to write one.
      if (autoDeleteWhenInvalid &&
          installerKey.AutoDelete &&
          await CountDeviceReferences(db, installerKey, cancellationToken) == 0)
      {
        db.AgentInstallerKeys.Remove(installerKey);
        await db.SaveChangesAsync(cancellationToken);
      }

      return HttpResult.Fail<AgentInstallerKey>(
        HttpResultErrorCode.BadRequest,
        GetInvalidityReason(installerKey, installerKey.UsedCount));
    }

    return HttpResult.Ok(installerKey);
  }

  private sealed record KeyRow(
    Guid Id,
    Guid CreatorId,
    string? CreatorName,
    DateTimeOffset CreatedAt,
    uint? AllowedUses,
    DateTimeOffset? Expiration,
    string? FriendlyName,
    DateTimeOffset? RevokedAt,
    InstallerKeyRevokedReason? RevokedReason,
    bool RevokeBlocksAuth,
    bool RevokeAutoUninstalls,
    bool AutoDelete,
    int UsageCount,
    int DeviceCount);
}
