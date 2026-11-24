using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptCreateRequestDto(
  [property: Required]
  [property: StringLength(200, MinimumLength = 1)]
  string Name,

  [property: StringLength(1000)]
  string? Description,

  string Content,
  Guid? FolderId,
  int TimeoutSeconds = 120,

  // Places the script in the caller's personal library, at the root when FolderId is null or in one
  // of the caller's own folders. A personal request into a folder owned by the tenant or another
  // user is rejected with 400. Without the flag, a folder's owner decides the library and the root
  // defaults to the tenant library.
  bool Personal = false);
