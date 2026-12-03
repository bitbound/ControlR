using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;

/// <summary>
/// Body for <c>POST /api/v1/installer-keys/{keyId}/revoke</c>. The key id travels in the route.
/// </summary>
public record RevokeInstallerKeyRequestDto(
  [property: JsonRequired]
  InstallerKeyRevokedReason Reason);
