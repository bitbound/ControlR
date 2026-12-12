using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.ApiClient.Interfaces.Agent;

public interface IAgentScriptDispatchApi
{
  [ApiRoute($"{HttpConstants.Agent.ScriptDispatchesEndpoint}", "GET")]
  Task<ApiResult<ScriptDispatchesResponseDto>> GetPendingDispatches(CancellationToken cancellationToken = default);
}
