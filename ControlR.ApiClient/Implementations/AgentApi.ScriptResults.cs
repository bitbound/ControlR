using ControlR.ApiClient.Interfaces.Agent;
using System.Net.Http.Json;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.ApiClient;

internal partial class AgentApi
{
  async Task<ApiResult> IAgentScriptApi.UploadScriptResult(ScriptResultRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        HttpConstants.Agent.ScriptResultsEndpoint,
        request,
        cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
    });
  }
}
