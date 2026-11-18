using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.ApiClient.Interfaces.Agent;

public interface IAgentPublicTenantsApi
{
  [ApiRoute($"{HttpConstants.Agent.PublicTenantsEndpoint}", "GET")]
  Task<ApiResult<PublicTenantsResponseDto>> GetPublicTenants(CancellationToken cancellationToken = default);
}
