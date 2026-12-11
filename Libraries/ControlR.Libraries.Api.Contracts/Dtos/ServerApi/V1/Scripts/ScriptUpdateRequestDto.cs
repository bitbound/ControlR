using ControlR.Libraries.Api.Contracts.Constants;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptUpdateRequestDto(
  [property: Required]
  [property: StringLength(DtoLimits.ScriptNameMaxLength, MinimumLength = 1)]
  string Name,

  [property: StringLength(DtoLimits.ScriptDescriptionMaxLength)]
  string? Description,

  [property: StringLength(DtoLimits.ScriptContentMaxLength)]
  string Content,
  Guid? FolderId,

  [property: Range(DtoLimits.ScriptTimeoutSecondsMin, DtoLimits.ScriptTimeoutSecondsMax)]
  int TimeoutSeconds,

  // The version the editor read, echoed back; a mismatch with the stored row is a conflict, so a stale editor cannot silently overwrite a newer save.
  DateTimeOffset? UpdatedAt);
