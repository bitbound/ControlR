using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IScriptsApi
{
  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptResponseDto>> CreateScript(Guid tenantId, ScriptCreateRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}/{{scriptId}}?tenantId={{tenantId}}", "DELETE")]
  Task<ApiResult> DeleteScript(Guid scriptId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<ScriptsResponseDto>> GetAllScripts(Guid tenantId, Guid? folderId = null, string? search = null, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}/{{scriptId}}?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<ScriptResponseDto>> GetScript(Guid scriptId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}/{{scriptId}}/schedules?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<DependentSchedulesResponseDto>> GetScriptSchedules(Guid scriptId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}/{{scriptId}}/folder?tenantId={{tenantId}}", "PUT")]
  Task<ApiResult<ScriptMoveResponseDto>> MoveScript(Guid scriptId, Guid tenantId, ScriptMoveRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptsEndpoint}/{{scriptId}}?tenantId={{tenantId}}", "PUT")]
  Task<ApiResult<ScriptResponseDto>> UpdateScript(Guid scriptId, Guid tenantId, ScriptUpdateRequestDto request, CancellationToken cancellationToken = default);
}
