namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

public record AgentInstallerKeyDto(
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
    int TotalUsageCount = 0,
    int DeviceCount = 0,
    InstallerKeyStatus Status = InstallerKeyStatus.Active,
    bool CanDelete = true,
    string? DeleteBlockedReason = null,
    bool CanRestore = false);
