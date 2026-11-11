using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  async Task<ApiResult<PwshExecutionResponseDto>> IDevicePwshApi.RunDevicePwsh(
    Guid deviceId,
    Guid tenantId,
    PwshExecutionRequestDto request,
    CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.DevicesEndpoint}/{deviceId}/pwsh?tenantId={tenantId}",
        request,
        cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<PwshExecutionResponseDto>(cancellationToken);
    });
  }
}
