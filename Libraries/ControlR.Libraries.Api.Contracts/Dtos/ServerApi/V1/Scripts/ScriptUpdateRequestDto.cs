using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public record ScriptUpdateRequestDto(
  [property: Required]
  [property: StringLength(200, MinimumLength = 1)]
  string Name,

  [property: StringLength(1000)]
  string? Description,

  string Content,
  Guid? FolderId,
  int TimeoutSeconds = 120);
