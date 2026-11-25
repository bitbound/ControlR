using ControlR.Libraries.Api.Contracts.Constants;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// Renames a folder, moves it, or both. A null <paramref name="ParentId"/> moves it to the root.
/// </summary>
public record ScriptFolderUpdateRequestDto(
  [property: Required]
  [property: StringLength(DtoLimits.ScriptFolderNameMaxLength, MinimumLength = 1)]
  string Name,
  Guid? ParentId);
