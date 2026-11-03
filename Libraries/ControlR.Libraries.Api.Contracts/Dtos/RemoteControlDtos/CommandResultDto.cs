namespace ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;

/// <summary>
/// A remote device's answer to a viewer command.  The relay carries no request/response round trip,
/// so an answer is its own message and <see cref="Correlation"/> echoes the send timestamp of the
/// command it answers.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record CommandResultDto(
  RemoteControlDtoType CommandKind,
  bool IsSuccess,
  string? Reason,
  long Correlation);
