using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Shared.Primitives;
using ControlR.Libraries.Viewer.Common;
using ControlR.Libraries.WebSocketRelay.Client;
using MessagePack;

namespace ControlR.Viewer.Avalonia.Tests;

// A viewer command that awaits an outcome only learns the truth if the responder answers it.  The
// relay has no request/response round trip, so the answer is a pushed DTO correlated by the command's
// send timestamp.  These pin that both halves agree on which commands get one, which is what stops a
// viewer waiting five seconds on a command no responder will ever answer.
public class RemoteControlCommandResultsTests
{
  private static readonly Dictionary<string, RemoteControlDtoType> _awaitedStreamMethods = new()
  {
    [nameof(IViewerRemoteControlStream.RequestClipboardText)] = RemoteControlDtoType.RequestClipboardText,
    [nameof(IViewerRemoteControlStream.SendCaptureSettings)] = RemoteControlDtoType.UpdateCaptureSettings,
    [nameof(IViewerRemoteControlStream.SendChangeDisplaysRequest)] = RemoteControlDtoType.ChangeDisplays,
    [nameof(IViewerRemoteControlStream.SendClipboardText)] = RemoteControlDtoType.ClipboardText,
    [nameof(IViewerRemoteControlStream.SendToggleBlockInput)] = RemoteControlDtoType.ToggleBlockInput,
    [nameof(IViewerRemoteControlStream.SendTogglePrivacyScreen)] = RemoteControlDtoType.TogglePrivacyScreen
  };

  // The correlation rides the wire inside the wrapper, so a round trip that loses the command's send
  // timestamp would leave every awaited command timing out.
  [Fact]
  public void Answer_ThroughTheWireFormat_StillMatchesItsCommand()
  {
    var command = CreateCommand(RemoteControlDtoType.ClipboardText);
    var answerWrapper = RemoteControlCommandResults.CreateAnswer(command, Result.Ok());

    var bytes = MessagePackSerializer.Serialize(
      answerWrapper,
      cancellationToken: TestContext.Current.CancellationToken);
    var received = MessagePackSerializer.Deserialize<RemoteControlDtoWrapper>(
      bytes,
      cancellationToken: TestContext.Current.CancellationToken);

    Assert.NotNull(RemoteControlCommandResults.TryReadAnswer(received, command));
  }

  [Fact]
  public void AwaitedStreamMethods_AnsweredKindsMatch()
  {
    var awaitedMethods = typeof(IViewerRemoteControlStream)
      .GetMethods()
      .Where(x => x.ReturnType == typeof(Task<HubResult>))
      .Select(x => x.Name)
      .OrderBy(x => x, StringComparer.Ordinal)
      .ToList();

    Assert.Equal(
      _awaitedStreamMethods.Keys.OrderBy(x => x, StringComparer.Ordinal),
      awaitedMethods);

    var answeredKinds = Enum.GetValues<RemoteControlDtoType>()
      .Where(RemoteControlCommandResults.IsAwaited)
      .ToList();

    Assert.Equal(
      _awaitedStreamMethods.Values.OrderBy(x => (int)x),
      answeredKinds.OrderBy(x => (int)x));
  }

  [Fact]
  public void CreateAnswer_Failure_CarriesTheDevicesReason()
  {
    var command = CreateCommand(RemoteControlDtoType.ClipboardText);

    var answer = RemoteControlCommandResults.CreateAnswer(
        command,
        Result.Fail("The clipboard is in use by another application."))
      .GetPayload<CommandResultDto>();

    Assert.False(answer.IsSuccess);
    Assert.Equal("The clipboard is in use by another application.", answer.Reason);
    Assert.Equal(RemoteControlDtoType.ClipboardText, answer.CommandKind);
    Assert.Equal(command.SendTimestamp, answer.Correlation);
  }

  [Fact]
  public void CreateAnswer_Success_CarriesNoReason()
  {
    var command = CreateCommand(RemoteControlDtoType.RequestClipboardText);

    var answer = RemoteControlCommandResults.CreateAnswer(command, Result.Ok())
      .GetPayload<CommandResultDto>();

    Assert.True(answer.IsSuccess);
    Assert.Null(answer.Reason);
  }

  [Fact]
  public void TryReadAnswer_AnotherCommandsAnswer_IsIgnored()
  {
    var command = CreateCommand(RemoteControlDtoType.ClipboardText);
    var otherCommand = CreateCommand(RemoteControlDtoType.ClipboardText);

    var answerWrapper = RemoteControlCommandResults.CreateAnswer(otherCommand, Result.Ok());

    Assert.Null(RemoteControlCommandResults.TryReadAnswer(answerWrapper, command));
    Assert.NotNull(RemoteControlCommandResults.TryReadAnswer(answerWrapper, otherCommand));
  }

  [Fact]
  public void TryReadAnswer_AnotherCommandsKind_IsIgnored()
  {
    var command = CreateCommand(RemoteControlDtoType.ClipboardText);
    var answerToOtherKind = RemoteControlCommandResults.CreateAnswer(
      CreateCommand(RemoteControlDtoType.ToggleBlockInput),
      Result.Ok());

    // Correlation alone is not enough.  An answer for block input must not settle a clipboard write.
    var replayed = new RemoteControlDtoWrapper
    {
      DtoType = answerToOtherKind.DtoType,
      Payload = answerToOtherKind.Payload,
      SendTimestamp = command.SendTimestamp
    };

    Assert.Null(RemoteControlCommandResults.TryReadAnswer(replayed, command));
  }

  [Fact]
  public void TryReadAnswer_NonAnswerMessage_IsIgnored()
  {
    var command = CreateCommand(RemoteControlDtoType.ClipboardText);

    Assert.Null(
      RemoteControlCommandResults.TryReadAnswer(
        CreateCommand(RemoteControlDtoType.ToastNotification),
        command));
  }

  private static RemoteControlDtoWrapper CreateCommand(RemoteControlDtoType dtoType) =>
    new()
    {
      DtoType = dtoType,
      Payload = [],
      SendTimestamp = TimeProvider.System.GetTimestamp()
    };
}
