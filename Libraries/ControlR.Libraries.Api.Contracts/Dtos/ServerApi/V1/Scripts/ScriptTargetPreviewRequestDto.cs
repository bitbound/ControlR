using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptTargetPreviewRequestDto(
  [property: Required]
  IReadOnlyList<ScriptScheduleTargetDto> Targets,
  bool RequireAllTargetKinds = true,
  int Page = 0,
  int PageSize = 50);
