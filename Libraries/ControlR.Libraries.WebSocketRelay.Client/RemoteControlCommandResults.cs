using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Shared.Primitives;
using MessagePack;

namespace ControlR.Libraries.WebSocketRelay.Client;

/// <summary>
/// Carries a remote device's answer to a viewer command over the relay, which has no request/response
/// round trip of its own.  A viewer that awaits an outcome sends through
/// <see cref="ManagedRelayStream.Send"/> and reads its answer back with
/// <see cref="TryReadAnswer"/>, while the responder answers with <see cref="CreateAnswer"/>.
/// Both sides key off <see cref="IsAwaited"/>, so a command never waits on an answer no one will send.
/// </summary>
public static class RemoteControlCommandResults
{
  /// <summary>
  /// The command kinds whose result a viewer awaits.  Input-rate kinds are absent on purpose:
  /// answering each keystroke would put a second message on the connection that carries the frames.
  /// </summary>
  private static readonly HashSet<RemoteControlDtoType> _awaitedKinds =
  [
    RemoteControlDtoType.ChangeDisplays,
    RemoteControlDtoType.ClipboardText,
    RemoteControlDtoType.RequestClipboardText,
    RemoteControlDtoType.ToggleBlockInput,
    RemoteControlDtoType.TogglePrivacyScreen,
    RemoteControlDtoType.UpdateCaptureSettings
  ];

  public static RemoteControlDtoWrapper CreateAnswer(
    RemoteControlDtoWrapper command,
    Result result) =>
    RemoteControlDtoWrapper.Create(
      new CommandResultDto(
        command.DtoType,
        result.IsSuccess,
        result.IsSuccess ? null : result.Reason,
        command.SendTimestamp),
      RemoteControlDtoType.CommandResult);

  public static bool IsAwaited(RemoteControlDtoType kind) =>
    _awaitedKinds.Contains(kind);

  /// <summary>
  /// Reads the answer to <paramref name="command"/> from a received wrapper, or returns null when the
  /// message answers something else.
  /// </summary>
  public static CommandResultDto? TryReadAnswer(
    RemoteControlDtoWrapper incoming,
    RemoteControlDtoWrapper command)
  {
    if (incoming.DtoType != RemoteControlDtoType.CommandResult)
    {
      return null;
    }

    var answer = MessagePackSerializer.Deserialize<CommandResultDto>(incoming.Payload);
    return answer.CommandKind == command.DtoType && answer.Correlation == command.SendTimestamp
      ? answer
      : null;
  }
}
