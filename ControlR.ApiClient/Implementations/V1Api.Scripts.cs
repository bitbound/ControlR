using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  async Task<ApiResult<ScriptResponseDto>> IScriptsApi.CreateScript(Guid tenantId, ScriptCreateRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.ScriptsEndpoint}?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptResponseDto>(cancellationToken);
    });
  }

  async Task<ApiResult> IScriptsApi.DeleteScript(Guid scriptId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.DeleteAsync(
        $"{HttpConstants.V1.ScriptsEndpoint}/{scriptId}?tenantId={tenantId}", cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
    });
  }

  async Task<ApiResult<ScriptsResponseDto>> IScriptsApi.GetAllScripts(Guid tenantId, Guid? folderId, string? search, CancellationToken cancellationToken)
  {
    var url = $"{HttpConstants.V1.ScriptsEndpoint}?tenantId={tenantId}";

    if (folderId is { } folder)
    {
      url += $"&folderId={folder}";
    }

    if (!string.IsNullOrWhiteSpace(search))
    {
      url += $"&search={Uri.EscapeDataString(search)}";
    }

    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<ScriptsResponseDto>(url, cancellationToken));
  }

  async Task<ApiResult<ScriptResponseDto>> IScriptsApi.GetScript(Guid scriptId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<ScriptResponseDto>(
        $"{HttpConstants.V1.ScriptsEndpoint}/{scriptId}?tenantId={tenantId}",
        cancellationToken));
  }

  async Task<ApiResult<DependentSchedulesResponseDto>> IScriptsApi.GetScriptSchedules(Guid scriptId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<DependentSchedulesResponseDto>(
        $"{HttpConstants.V1.ScriptsEndpoint}/{scriptId}/schedules?tenantId={tenantId}",
        cancellationToken));
  }

  async Task<ApiResult<ScriptMoveResponseDto>> IScriptsApi.MoveScript(Guid scriptId, Guid tenantId, ScriptMoveRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PutAsJsonAsync(
        $"{HttpConstants.V1.ScriptsEndpoint}/{scriptId}/folder?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptMoveResponseDto>(cancellationToken);
    });
  }

  async Task<ApiResult<ScriptResponseDto>> IScriptsApi.UpdateScript(Guid scriptId, Guid tenantId, ScriptUpdateRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PutAsJsonAsync(
        $"{HttpConstants.V1.ScriptsEndpoint}/{scriptId}?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptResponseDto>(cancellationToken);
    });
  }
}
