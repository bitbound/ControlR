using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IPublicTenantsApi
{
  [ApiRoute($"{HttpConstants.V1.PublicTenantsEndpoint}", "GET")]
  Task<ApiResult<PublicTenantsResponseDto>> GetPublicTenants(CancellationToken cancellationToken = default);
}
