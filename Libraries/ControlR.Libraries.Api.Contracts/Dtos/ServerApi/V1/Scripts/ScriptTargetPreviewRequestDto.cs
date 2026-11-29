using ControlR.Libraries.Api.Contracts.FilterSort;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptTargetPreviewRequestDto(
  [property: Required]
  IReadOnlyList<ScriptScheduleTargetDto> Targets,
  FilterMatchMode TargetFilterMatchMode = FilterMatchMode.All,
  int Page = 0,
  int PageSize = 50);
