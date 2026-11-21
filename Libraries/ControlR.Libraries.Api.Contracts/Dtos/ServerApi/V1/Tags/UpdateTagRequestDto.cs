using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Tags;

public record UpdateTagRequestDto(
  [property: Required]
  [property: StringLength(50, MinimumLength = 1)]
  string Name);
