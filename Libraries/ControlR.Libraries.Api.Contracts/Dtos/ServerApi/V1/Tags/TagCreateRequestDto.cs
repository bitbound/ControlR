using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Tags;

public record TagCreateRequestDto(
  [property: Required]
  [property: StringLength(50, MinimumLength = 1)]
  string Name,

  TagType Type);
