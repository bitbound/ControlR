namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

public class PublicTenantsResponseDto
{
  public IReadOnlyList<PublicTenantDto> Items { get; set; } = [];
}
