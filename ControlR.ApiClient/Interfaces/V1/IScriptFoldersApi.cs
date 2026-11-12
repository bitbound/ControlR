using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IScriptFoldersApi
{
  [ApiRoute($"{HttpConstants.V1.ScriptFoldersEndpoint}?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptFolderResponseDto>> CreateFolder(Guid tenantId, ScriptFolderCreateRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptFoldersEndpoint}/{{folderId}}?tenantId={{tenantId}}", "DELETE")]
  Task<ApiResult> DeleteFolder(Guid folderId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptFoldersEndpoint}?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<ScriptFoldersResponseDto>> GetAllFolders(Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptFoldersEndpoint}/{{folderId}}?tenantId={{tenantId}}", "PUT")]
  Task<ApiResult<ScriptFolderResponseDto>> UpdateFolder(Guid folderId, Guid tenantId, ScriptFolderUpdateRequestDto request, CancellationToken cancellationToken = default);
}
