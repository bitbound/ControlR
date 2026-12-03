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
  int DeviceCount = 0);
