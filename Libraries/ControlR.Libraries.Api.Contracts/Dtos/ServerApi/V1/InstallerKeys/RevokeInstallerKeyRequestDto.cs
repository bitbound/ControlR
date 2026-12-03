namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;

/// <summary>
/// Body for <c>POST /api/v1/installer-keys/{keyId}/revoke</c>. The key id travels in the route, and an omitted reason is recorded as <c>Retired</c>.
/// </summary>
public record RevokeInstallerKeyRequestDto(
  InstallerKeyRevokedReason Reason = InstallerKeyRevokedReason.Retired);
