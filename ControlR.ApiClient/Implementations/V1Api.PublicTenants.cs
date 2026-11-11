using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  async Task<ApiResult<PublicTenantsResponseDto>> IPublicTenantsApi.GetPublicTenants(CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<PublicTenantsResponseDto>(
        HttpConstants.V1.PublicTenantsEndpoint,
        cancellationToken));
  }
}
