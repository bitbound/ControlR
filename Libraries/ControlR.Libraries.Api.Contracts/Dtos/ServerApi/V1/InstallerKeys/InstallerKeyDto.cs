namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;

public record InstallerKeyDto(
  Guid Id,
  Guid CreatorId,
  string? CreatorName,
  InstallerKeyType KeyType,
  DateTimeOffset CreatedAt,
  uint? AllowedUses = null,
  DateTimeOffset? Expiration = null,
  string? FriendlyName = null,
  int UsageCount = 0,
  DateTimeOffset? RevokedAt = null,
  InstallerKeyRevokedReason? RevokedReason = null,
  bool RevokeBlocksAuth = false,
  bool RevokeAutoUninstalls = false,
  bool AutoDelete = false,
  // This counts every usage the server still stores, while UsageCount stops at the history window.
  int TotalUsageCount = 0,
  // The server refuses to delete a key while this count is not zero.
  int DeviceCount = 0,
  // What the key can still do, decided by the server at read time against the server clock.
  InstallerKeyStatus Status = InstallerKeyStatus.Active,
  // False while the server would refuse the delete. The reason is the same text the delete returns.
  bool CanDelete = true,
  string? DeleteBlockedReason = null,
  // True while restoring the key would succeed. A key that was never revoked reports false.
  bool CanRestore = false);
