using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

/// <summary>
/// Body for <c>POST /api/v1/installer-keys</c>.
/// <c>AllowedUses</c> and <c>Expiration</c> set the key's limits, and a key with neither is persistent. <c>KeyType</c> is accepted for compatibility with released callers and is otherwise ignored.
/// Revocation always blocks new installs. <c>RevokeBlocksAuth</c> also refuses enrolled agents at their next handshake, and <c>RevokeAutoUninstalls</c> or a revocation with reason <c>Compromised</c> also commands an uninstall of the devices installed with the key.
/// <c>AutoDelete</c> removes a limited key the next time it is checked after it expires or uses up its limit, as long as no device references it. Nothing removes the key on its own when it becomes unusable.
/// </summary>
public record CreateInstallerKeyRequestDto(
  [property: Required]
  Guid TenantId,
  // TODO: Deprecated in v0.31.x. Remove in v0.32.x.
  InstallerKeyType KeyType = InstallerKeyType.Unknown,
  string? FriendlyName = null,
  uint? AllowedUses = null,
  DateTimeOffset? Expiration = null,
  bool RevokeBlocksAuth = false,
  bool RevokeAutoUninstalls = false,
  bool AutoDelete = false);
