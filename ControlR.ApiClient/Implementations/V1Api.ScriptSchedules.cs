using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  async Task<ApiResult<ScriptScheduleDto>> IScriptSchedulesApi.CreateSchedule(Guid tenantId, ScriptScheduleCreateRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptScheduleDto>(cancellationToken);
    });
  }

  async Task<ApiResult> IScriptSchedulesApi.DeleteSchedule(Guid scheduleId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.DeleteAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}?tenantId={tenantId}", cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
    });
  }

  async Task<ApiResult<ScriptSchedulesResponseDto>> IScriptSchedulesApi.GetAllSchedules(Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<ScriptSchedulesResponseDto>(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}?tenantId={tenantId}",
        cancellationToken));
  }

  async Task<ApiResult<ScriptScheduleDto>> IScriptSchedulesApi.GetSchedule(Guid scheduleId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<ScriptScheduleDto>(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}?tenantId={tenantId}",
        cancellationToken));
  }

  async Task<ApiResult<ScriptRunResultOutputDto>> IScriptSchedulesApi.GetScheduleRunResultOutput(Guid scheduleId, Guid runId, Guid resultId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<ScriptRunResultOutputDto>(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}/runs/{runId}/results/{resultId}/output?tenantId={tenantId}",
        cancellationToken));
  }

  async Task<ApiResult<ScriptTargetPreviewResponseDto>> IScriptSchedulesApi.PreviewTargets(Guid tenantId, ScriptTargetPreviewRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/target-preview?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptTargetPreviewResponseDto>(cancellationToken);
    });
  }

  async Task<ApiResult<ScriptScheduleDto>> IScriptSchedulesApi.RunSchedule(Guid scheduleId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}/run?tenantId={tenantId}", null, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptScheduleDto>(cancellationToken);
    });
  }

  async Task<ApiResult<ScriptRunResultsResponseDto>> IScriptSchedulesApi.SearchScheduleRunResults(Guid scheduleId, Guid runId, Guid tenantId, ScriptRunResultSearchRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}/runs/{runId}/results/search?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptRunResultsResponseDto>(cancellationToken);
    });
  }

  async Task<ApiResult<ScriptRunsResponseDto>> IScriptSchedulesApi.SearchScheduleRuns(Guid scheduleId, Guid tenantId, ScriptRunSearchRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}/runs/search?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptRunsResponseDto>(cancellationToken);
    });
  }

  async Task<ApiResult<ScriptScheduleDto>> IScriptSchedulesApi.UpdateSchedule(Guid scheduleId, Guid tenantId, ScriptScheduleUpdateRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PutAsJsonAsync(
        $"{HttpConstants.V1.ScriptSchedulesEndpoint}/{scheduleId}?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptScheduleDto>(cancellationToken);
    });
  }
}
