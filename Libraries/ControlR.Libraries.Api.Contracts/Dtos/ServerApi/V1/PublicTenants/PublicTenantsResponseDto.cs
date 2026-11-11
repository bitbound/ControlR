namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;

public class PublicTenantsResponseDto
{
  public IReadOnlyList<PublicTenantDto> Items { get; set; } = [];
}
