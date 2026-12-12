using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.ApiClient.Interfaces.V1;

public interface IScriptSchedulesApi
{
  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptScheduleDto>> CreateSchedule(Guid tenantId, ScriptScheduleCreateRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}?tenantId={{tenantId}}", "DELETE")]
  Task<ApiResult> DeleteSchedule(Guid scheduleId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<ScriptSchedulesResponseDto>> GetAllSchedules(Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<ScriptScheduleDto>> GetSchedule(Guid scheduleId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}/runs/{{runId}}/results/{{resultId}}/output?tenantId={{tenantId}}", "GET")]
  Task<ApiResult<ScriptRunResultOutputDto>> GetScheduleRunResultOutput(Guid scheduleId, Guid runId, Guid resultId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/target-preview?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptTargetPreviewResponseDto>> PreviewTargets(Guid tenantId, ScriptTargetPreviewRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}/run?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptScheduleDto>> RunSchedule(Guid scheduleId, Guid tenantId, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}/runs/{{runId}}/results/search?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptRunResultsResponseDto>> SearchScheduleRunResults(Guid scheduleId, Guid runId, Guid tenantId, ScriptRunResultSearchRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}/runs/search?tenantId={{tenantId}}", "POST")]
  Task<ApiResult<ScriptRunsResponseDto>> SearchScheduleRuns(Guid scheduleId, Guid tenantId, ScriptRunSearchRequestDto request, CancellationToken cancellationToken = default);

  [ApiRoute($"{HttpConstants.V1.ScriptSchedulesEndpoint}/{{scheduleId}}?tenantId={{tenantId}}", "PUT")]
  Task<ApiResult<ScriptScheduleDto>> UpdateSchedule(Guid scheduleId, Guid tenantId, ScriptScheduleUpdateRequestDto request, CancellationToken cancellationToken = default);
}
