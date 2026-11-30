using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.ApiClient.Interfaces.Agent;

public interface IAgentScriptApi
{
  [ApiRoute($"{HttpConstants.Agent.ScriptResultsEndpoint}", "POST")]
  Task<ApiResult> UploadScriptResult(ScriptResultRequestDto request, CancellationToken cancellationToken = default);
}
