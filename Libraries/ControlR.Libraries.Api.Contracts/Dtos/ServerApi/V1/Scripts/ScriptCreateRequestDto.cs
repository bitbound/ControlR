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

  // Only consulted when FolderId is null. A folder's owner decides the library for a script filed
  // into it. At the root this flag picks the caller's personal library over the tenant library.
  bool Personal = false);
