using System.Net.WebSockets;
using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Services.StateManagement;
using ControlR.Libraries.Viewer.Common;
using ControlR.Libraries.Viewer.Common.State;
using ControlR.Web.Client.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins how the held modifier buttons reach the wire: toggling one sends nothing, a key pressed
/// alongside them sends the chord and releases them, and untoggling the only held modifier taps
/// that key on its own.
/// </summary>
public class SystemKeyServiceTests
{
  private static SystemKey Control { get; } = new("Ctrl", [KeyStroke.Control]);
  private static SystemKey Shift { get; } = new("Shift", [KeyStroke.Shift]);
  private static SystemKey Tab { get; } = new("Tab", [KeyStroke.Tab]);
  private static SystemKey Win { get; } = new("Win", [KeyStroke.Meta]);

  [Fact]
  public async Task Clear_WhenModifiersAreHeld_DropsThemWithoutSending()
  {
    var host = new Host();
    host.Service.Hold(Control);

    host.Service.Clear();

    Assert.Empty(host.SentKeys);
    Assert.False(host.Service.AreModifiersHeld);
  }

  [Fact]
  public async Task Hold_WhenAModifierIsToggled_SendsNothing()
  {
    var host = new Host();

    host.Service.Hold(Control);

    Assert.Empty(host.SentKeys);
    Assert.True(host.Service.AreModifiersHeld);
  }

  [Fact]
  public void Hold_WhenAnEquivalentKeyIsAlreadyHeld_DoesNotAddIt()
  {
    var host = new Host();
    host.Service.Hold(Control);

    host.Service.Hold(new SystemKey("Ctrl", [KeyStroke.Control]));

    Assert.Equal([Control], host.Service.HeldModifiers);
  }

  [Fact]
  public async Task Release_WhenAnotherModifierIsStillHeld_SendsNothing()
  {
    var host = new Host();
    host.Service.Hold(Control);
    host.Service.Hold(Shift);

    await host.Service.Release(Control, CancellationToken.None);

    Assert.Empty(host.SentKeys);
    Assert.Equal([Shift], host.Service.HeldModifiers);
  }

  [Fact]
  public async Task Release_WhenItIsTheOnlyHeldModifier_TapsThatKey()
  {
    var host = new Host();
    host.Service.Hold(Win);

    await host.Service.Release(Win, CancellationToken.None);

    Assert.Equal(
      [
        new SentKey("Meta", "MetaLeft", true, new(false, false, false, true)),
        new SentKey("Meta", "MetaLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
    Assert.False(host.Service.AreModifiersHeld);
  }

  [Fact]
  public async Task SendKey_WhenSessionDropsMidSequence_StopsAndResetsRemoteKeyboardState()
  {
    var host = new Host(dropSessionAfterSends: 2);
    host.Service.Hold(Control);
    host.Service.Hold(Shift);

    var result = await host.Service.SendKey(Tab, CancellationToken.None);

    Assert.False(result);
    Assert.Equal(
      [
        new SentKey("Control", "ControlLeft", true, new(true, false, false, false)),
        new SentKey("Shift", "ShiftLeft", true, new(true, true, false, false)),
      ],
      host.SentKeys);
    Assert.Equal(1, host.ResetCount);
  }

  [Fact]
  public async Task SendKey_WhenTheCallerCancelsMidSequence_StillReleasesHeldModifiers()
  {
    var host = new Host(cancelCallerAfterSends: 2);
    host.Service.Hold(Control);
    host.Service.Hold(Shift);

    await host.Service.SendKey(Tab, host.CallerCts!.Token);

    Assert.Equal(
      [
        new SentKey("Control", "ControlLeft", true, new(true, false, false, false)),
        new SentKey("Shift", "ShiftLeft", true, new(true, true, false, false)),
        new SentKey("Shift", "ShiftLeft", false, new(true, false, false, false)),
        new SentKey("Control", "ControlLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
  }

  [Fact]
  public async Task SendKey_WhenTwoModifiersAreHeld_PressesInOrderAndReleasesInReverse()
  {
    var host = new Host();
    host.Service.Hold(Control);
    host.Service.Hold(Shift);

    var result = await host.Service.SendKey(Tab, CancellationToken.None);

    Assert.True(result);
    Assert.Equal(
      [
        new SentKey("Control", "ControlLeft", true, new(true, false, false, false)),
        new SentKey("Shift", "ShiftLeft", true, new(true, true, false, false)),
        new SentKey("Tab", "Tab", true, new(true, true, false, false)),
        new SentKey("Tab", "Tab", false, new(true, true, false, false)),
        new SentKey("Shift", "ShiftLeft", false, new(true, false, false, false)),
        new SentKey("Control", "ControlLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
    Assert.False(host.Service.AreModifiersHeld);
  }

  [Fact]
  public async Task SendKey_WhenViewOnlyIsEnabled_SendsNothing()
  {
    var host = new Host(isViewOnly: true);
    host.Service.Hold(Win);

    var result = await host.Service.SendKey(Tab, CancellationToken.None);

    Assert.False(result);
    Assert.Empty(host.SentKeys);
  }

  private sealed record SentKey(string Key, string? Code, bool IsPressed, KeyEventModifiersDto Modifiers);

  private sealed class Host
  {
    private readonly int? _cancelCallerAfterSends;
    private readonly int? _dropSessionAfterSends;
    private bool _isSessionOpen = true;

    public Host(bool isViewOnly = false, int? dropSessionAfterSends = null, int? cancelCallerAfterSends = null)
    {
      _dropSessionAfterSends = dropSessionAfterSends;
      _cancelCallerAfterSends = cancelCallerAfterSends;

      if (cancelCallerAfterSends is not null)
      {
        CallerCts = new CancellationTokenSource();
      }

      var state = new RemoteControlState(NullLogger<ObservableState>.Instance);
      state.IsViewOnlyEnabled = isViewOnly;

      var stream = new Mock<IViewerRemoteControlStream> { DefaultValue = DefaultValue.Mock };
      stream.SetupGet(x => x.State)
        .Returns(() => _isSessionOpen ? WebSocketState.Open : WebSocketState.Closed);
      stream.SetupGet(x => x.IsConnected).Returns(() => _isSessionOpen);
      stream
        .Setup(x => x.SendKeyEvent(
          It.IsAny<string>(),
          It.IsAny<string?>(),
          It.IsAny<bool>(),
          It.IsAny<KeyboardInputMode>(),
          It.IsAny<KeyEventModifiersDto>(),
          It.IsAny<CancellationToken>()))
        .Callback((string key, string? code, bool isPressed, KeyboardInputMode _, KeyEventModifiersDto modifiers, CancellationToken token) =>
        {
          // The real stream swallows a canceled send, so the mock drops it the same way.
          if (token.IsCancellationRequested)
          {
            return;
          }

          SentKeys.Add(new SentKey(key, code, isPressed, modifiers));

          if (_dropSessionAfterSends is { } limit && SentKeys.Count >= limit)
          {
            _isSessionOpen = false;
          }

          if (_cancelCallerAfterSends is { } cancelLimit && SentKeys.Count >= cancelLimit)
          {
            CallerCts?.Cancel();
          }
        })
        .Returns(Task.CompletedTask);
      stream
        .Setup(x => x.SendKeyboardStateReset(It.IsAny<CancellationToken>()))
        .Callback(() => ResetCount++)
        .Returns(Task.CompletedTask);

      Service = new SystemKeyService(stream.Object, state, NullLogger<ObservableState>.Instance);
    }

    public CancellationTokenSource? CallerCts { get; }
    public int ResetCount { get; private set; }
    public List<SentKey> SentKeys { get; } = [];
    public SystemKeyService Service { get; }
  }
}
