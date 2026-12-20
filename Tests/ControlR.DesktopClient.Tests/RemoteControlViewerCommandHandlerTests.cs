using Bitbound.SimpleMessenger;
using ControlR.DesktopClient.Common.Messages;
using ControlR.DesktopClient.Common.Options;
using ControlR.DesktopClient.Common.ServiceInterfaces;
using ControlR.DesktopClient.Common.Services;
using ControlR.DesktopClient.Common.State;
using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Shared.Primitives;
using ControlR.Libraries.Shared.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace ControlR.DesktopClient.Tests;

public class RemoteControlViewerCommandHandlerTests
{
  [Fact]
  public async Task Handle_ClipboardTextRejectedByOperatingSystem_ReturnsThatFailure()
  {
    const string reason = "The clipboard is in use by another application.";
    var clipboardManager = new Mock<IClipboardManager>();
    clipboardManager
      .Setup(x => x.SetText("secret"))
      .ReturnsAsync(Result.Fail(reason));

    var result = await CreateSut(clipboardManager.Object)
      .Handle(CreateClipboardWrapper("secret"));

    Assert.False(result.IsSuccess);
    Assert.Equal(reason, result.Reason);
  }

  [Fact]
  public async Task Handle_ClipboardTextWritten_ReturnsSuccess()
  {
    var clipboardManager = new Mock<IClipboardManager>();
    clipboardManager
      .Setup(x => x.SetText("secret"))
      .ReturnsAsync(Result.Ok());

    var result = await CreateSut(clipboardManager.Object)
      .Handle(CreateClipboardWrapper("secret"));

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task Handle_ToggleBlockInputOnNonWindows_SendsFailedResultWithoutToggling()
  {
    var inputSimulator = new Mock<IInputSimulator>();
    var sentMessages = CreateSentMessageCapture(out var messenger);

    var result = await CreateSut(
        inputSimulator: inputSimulator.Object,
        messenger: messenger.Object)
      .Handle(RemoteControlDtoWrapper.Create(new ToggleBlockInputDto(true), RemoteControlDtoType.ToggleBlockInput));

    Assert.True(result.IsSuccess);
    var message = Assert.Single(sentMessages);
    var dto = message.Wrapper.GetPayload<BlockInputResultDto>();
    Assert.False(dto.IsSuccess);
    Assert.False(dto.FinalState);
    inputSimulator.Verify(x => x.SetBlockInput(It.IsAny<bool>()), Times.Never);
  }

  [Fact]
  public async Task Handle_TogglePrivacyScreenOnNonWindows_SendsFailedResultWithoutToggling()
  {
    var displayManager = new Mock<IDisplayManager>();
    var sentMessages = CreateSentMessageCapture(out var messenger);

    var result = await CreateSut(
        displayManager: displayManager.Object,
        messenger: messenger.Object)
      .Handle(RemoteControlDtoWrapper.Create(new TogglePrivacyScreenDto(true), RemoteControlDtoType.TogglePrivacyScreen));

    Assert.True(result.IsSuccess);
    var message = Assert.Single(sentMessages);
    var dto = message.Wrapper.GetPayload<PrivacyScreenResultDto>();
    Assert.False(dto.IsSuccess);
    Assert.False(dto.FinalState);
    displayManager.Verify(x => x.SetPrivacyScreen(It.IsAny<bool>()), Times.Never);
  }

  private static RemoteControlDtoWrapper CreateClipboardWrapper(string text) =>
    RemoteControlDtoWrapper.Create(new ClipboardTextDto(text, Guid.NewGuid()), RemoteControlDtoType.ClipboardText);

  private static List<SendRemoteControlDtoToViewerMessage> CreateSentMessageCapture(
    out Mock<IMessenger> messenger)
  {
    var sentMessages = new List<SendRemoteControlDtoToViewerMessage>();
    messenger = new Mock<IMessenger>();
    messenger
      .Setup(x => x.Send(It.IsAny<SendRemoteControlDtoToViewerMessage>()))
      .Callback<SendRemoteControlDtoToViewerMessage>(m => sentMessages.Add(m));
    return sentMessages;
  }

  private static RemoteControlViewerCommandHandler CreateSut(
    IClipboardManager? clipboardManager = null,
    IDisplayManager? displayManager = null,
    IInputSimulator? inputSimulator = null,
    IMessenger? messenger = null,
    ISystemEnvironment? systemEnvironment = null) =>
    new(
      Mock.Of<IHostApplicationLifetime>(),
      clipboardManager ?? Mock.Of<IClipboardManager>(),
      new Mock<IDesktopCapturerFactory>().Object,
      displayManager ?? Mock.Of<IDisplayManager>(),
      inputSimulator ?? Mock.Of<IInputSimulator>(),
      messenger ?? Mock.Of<IMessenger>(),
      Mock.Of<IRemoteControlSessionState>(),
      systemEnvironment ?? Mock.Of<ISystemEnvironment>(),
      Options.Create(new RemoteControlSessionOptions()),
      NullLogger<RemoteControlViewerCommandHandler>.Instance);
}
