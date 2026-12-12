
namespace ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;

[MessagePackObject(keyAsPropertyName: true)]
public record MovePointerDto(
  double NormalizedX,
  double NormalizedY);
