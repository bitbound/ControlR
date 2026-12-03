using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

/// <summary>
/// Body for <c>POST /api/v1/installer-keys</c>.
/// Revocation always blocks new installs. <c>RevokeBlocksAuth</c> also refuses enrolled agents at their next handshake, and <c>RevokeAutoUninstalls</c> or a revocation with reason <c>Compromised</c> also commands an uninstall of the devices installed with the key.
/// <c>AutoDelete</c> removes a time-based or usage-based key once it expires or uses up, as long as no device references it.
/// </summary>
public record CreateInstallerKeyRequestDto(
  [property: Required]
  Guid TenantId,
  InstallerKeyType KeyType,
  string? FriendlyName = null,
  uint? AllowedUses = null,
  DateTimeOffset? Expiration = null,
  bool RevokeBlocksAuth = false,
  bool RevokeAutoUninstalls = false,
  bool AutoDelete = false);
