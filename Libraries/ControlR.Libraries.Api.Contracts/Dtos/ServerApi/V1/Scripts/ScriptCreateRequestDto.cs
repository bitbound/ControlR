using ControlR.Libraries.Api.Contracts.Constants;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptCreateRequestDto(
  [property: Required]
  [property: StringLength(DtoLimits.ScriptNameMaxLength, MinimumLength = 1)]
  string Name,

  [property: StringLength(DtoLimits.ScriptDescriptionMaxLength)]
  string? Description,

  [property: StringLength(DtoLimits.ScriptContentMaxLength)]
  string Content,
  Guid? FolderId,

  [property: Range(DtoLimits.ScriptTimeoutSecondsMin, DtoLimits.ScriptTimeoutSecondsMax)]
  int TimeoutSeconds = DtoLimits.ScriptTimeoutSecondsDefault,

  // Places the script in the caller's personal library, at the root when FolderId is null or in one
  // of the caller's own folders. A personal request into a folder owned by the tenant or another
  // user is rejected with 400. Without the flag, a folder's owner decides the library and the root
  // defaults to the tenant library.
  bool Personal = false);
