using System.Net.Http.Json;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.ApiClient;

internal partial class V1Api
{
  async Task<ApiResult<ScriptFolderResponseDto>> IScriptFoldersApi.CreateFolder(Guid tenantId, ScriptFolderCreateRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PostAsJsonAsync(
        $"{HttpConstants.V1.ScriptFoldersEndpoint}?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptFolderResponseDto>(cancellationToken);
    });
  }

  async Task<ApiResult> IScriptFoldersApi.DeleteFolder(Guid folderId, Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.DeleteAsync(
        $"{HttpConstants.V1.ScriptFoldersEndpoint}/{folderId}?tenantId={tenantId}", cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
    });
  }

  async Task<ApiResult<ScriptFoldersResponseDto>> IScriptFoldersApi.GetAllFolders(Guid tenantId, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
      await _client.HttpClient.GetFromJsonAsync<ScriptFoldersResponseDto>(
        $"{HttpConstants.V1.ScriptFoldersEndpoint}?tenantId={tenantId}",
        cancellationToken));
  }

  async Task<ApiResult<ScriptFolderResponseDto>> IScriptFoldersApi.UpdateFolder(Guid folderId, Guid tenantId, ScriptFolderUpdateRequestDto request, CancellationToken cancellationToken)
  {
    return await _client.ExecuteApiCall(async () =>
    {
      using var response = await _client.HttpClient.PutAsJsonAsync(
        $"{HttpConstants.V1.ScriptFoldersEndpoint}/{folderId}?tenantId={tenantId}", request, cancellationToken);
      await response.EnsureSuccessStatusCodeWithDetails();
      return await response.Content.ReadFromJsonAsync<ScriptFolderResponseDto>(cancellationToken);
    });
  }
}
