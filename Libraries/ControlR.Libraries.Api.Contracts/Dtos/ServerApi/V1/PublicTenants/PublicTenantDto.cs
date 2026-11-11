namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;

/// <summary>
/// A tenant offered to an unauthenticated caller so it can pick which tenant to connect to. Only the
/// identifier and the display name are exposed. Never add another member here, because this shape is
/// served without a login.
/// </summary>
public record PublicTenantDto(
  Guid TenantId,
  string? Name);
