using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IIceServersApi
{
  [ApiRoute($"{HttpConstants.V1.IceServersEndpoint}", "GET")]
  Task<ApiResult<IceServersResponseDto>> GetIceServers(CancellationToken cancellationToken = default);
}
