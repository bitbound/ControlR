using System.Net.WebSockets;
using System.Runtime.InteropServices;
using Bunit;
using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Shared.Services.StateManagement;
using ControlR.Libraries.Signalr.Client;
using ControlR.Libraries.Viewer.Common;
using ControlR.Libraries.Viewer.Common.State;
using ControlR.Web.Client.Components.RemoteDisplays;
using ControlR.Web.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using InternalDtos = ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins what the Input popover's system key buttons put on the wire: modifiers pressed in order and
/// released in reverse, the modifier flags a browser would report, a lost session stopping the
/// sequence and resetting the remote keyboard state, and the platform-specific button set.
/// </summary>
public class InputPopoverSystemKeyTests
{
  [Fact]
  public async Task SendKeyChord_WhenMetaIsHeld_SendsTheChordWithTheSessionInputMode()
  {
    await using var host = new Host(SystemPlatform.Windows, inputMode: KeyboardInputMode.Physical);

    await host.ClickChord("Win+R");

    host.WaitForAssertion(() => Assert.Equal(4, host.SentKeys.Count));
    Assert.Equal(
      [
        new SentKey("Meta", "MetaLeft", true, new(false, false, false, true)),
        new SentKey("r", "KeyR", true, new(false, false, false, true)),
        new SentKey("r", "KeyR", false, new(false, false, false, true)),
        new SentKey("Meta", "MetaLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
    Assert.All(host.SentInputModes, mode => Assert.Equal(KeyboardInputMode.Physical, mode));
  }

  [Fact]
  public async Task SendKeyChord_WhenSessionDropsMidSequence_StopsAndResetsRemoteKeyboardState()
  {
    await using var host = new Host(SystemPlatform.Windows, dropSessionAfterSends: 2);

    await host.ClickChord("Ctrl+Shift+Esc");

    host.WaitForAssertion(() => Assert.Equal(1, host.ResetCount));
    Assert.Equal(
      [
        new SentKey("Control", "ControlLeft", true, new(true, false, false, false)),
        new SentKey("Shift", "ShiftLeft", true, new(true, true, false, false)),
      ],
      host.SentKeys);
  }

  [Fact]
  public async Task SendKeyChord_WhenTwoModifiersAreHeld_PressesInOrderAndReleasesInReverse()
  {
    await using var host = new Host(SystemPlatform.Windows);

    await host.ClickChord("Ctrl+Shift+Esc");

    host.WaitForAssertion(() => Assert.Equal(6, host.SentKeys.Count));
    Assert.Equal(
      [
        new SentKey("Control", "ControlLeft", true, new(true, false, false, false)),
        new SentKey("Shift", "ShiftLeft", true, new(true, true, false, false)),
        new SentKey("Escape", "Escape", true, new(true, true, false, false)),
        new SentKey("Escape", "Escape", false, new(true, true, false, false)),
        new SentKey("Shift", "ShiftLeft", false, new(true, false, false, false)),
        new SentKey("Control", "ControlLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
  }

  [Fact]
  public async Task SystemKeyButtons_WhenDeviceIsLinux_OfferSuperInsteadOfWindowsShortcuts()
  {
    await using var host = new Host(SystemPlatform.Linux);

    var labels = host.ButtonLabels();

    Assert.Contains("Super", labels);
    Assert.Contains("Alt+Tab", labels);
    Assert.DoesNotContain("Win", labels);
    Assert.DoesNotContain("Win+R", labels);
  }

  [Fact]
  public async Task SystemKeyButtons_WhenViewOnlyIsEnabled_AreHidden()
  {
    await using var interactive = new Host(SystemPlatform.Windows);
    await using var viewOnly = new Host(SystemPlatform.Windows, isViewOnly: true);

    Assert.Contains("Win+R", interactive.ButtonLabels());
    Assert.DoesNotContain("Win+R", viewOnly.ButtonLabels());
  }

  private static InternalDtos.DeviceResponseDto CreateDevice(SystemPlatform platform)
  {
    return new InternalDtos.DeviceResponseDto(
      Name: "Test Device",
      AgentVersion: "1.0.0",
      CpuUtilization: 0,
      Id: Guid.NewGuid(),
      Is64Bit: true,
      IsOnline: true,
      LastSeen: DateTimeOffset.UtcNow,
      OsArchitecture: Architecture.X64,
      Platform: platform,
      ProcessorCount: 4,
      ConnectionId: "test-connection",
      OsDescription: "Test OS",
      TenantId: Guid.NewGuid(),
      TotalMemory: 8,
      TotalStorage: 256,
      UsedMemory: 4,
      UsedStorage: 128,
      CurrentUsers: [],
      MacAddresses: [],
      PublicIpV4: "203.0.113.10",
      PublicIpV6: "2001:db8::10",
      LocalIpV4: "192.168.0.10",
      LocalIpV6: "fe80::10",
      Drives: [],
      IsOutdated: false);
  }

  private sealed record SentKey(string Key, string? Code, bool IsPressed, KeyEventModifiersDto Modifiers);

  private sealed class Host : IAsyncDisposable
  {
    private readonly BunitContext _ctx = new();
    private readonly IRenderedComponent<InputPopover> _cut;
    private readonly int? _dropSessionAfterSends;
    private bool _isSessionOpen = true;

    public Host(
      SystemPlatform platform,
      KeyboardInputMode inputMode = KeyboardInputMode.Auto,
      bool isViewOnly = false,
      int? dropSessionAfterSends = null)
    {
      _dropSessionAfterSends = dropSessionAfterSends;

      var deviceState = new DeviceState(NullLogger<DeviceState>.Instance);
      deviceState.CurrentDevice = CreateDevice(platform);

      var remoteControlState = new RemoteControlState(NullLogger<ObservableState>.Instance);
      remoteControlState.KeyboardInputMode = inputMode;
      remoteControlState.IsViewOnlyEnabled = isViewOnly;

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
        .Callback((string key, string? code, bool isPressed, KeyboardInputMode mode, KeyEventModifiersDto modifiers, CancellationToken _) =>
        {
          SentKeys.Add(new SentKey(key, code, isPressed, modifiers));
          SentInputModes.Add(mode);

          if (_dropSessionAfterSends is { } limit && SentKeys.Count >= limit)
          {
            _isSessionOpen = false;
          }
        })
        .Returns(Task.CompletedTask);
      stream
        .Setup(x => x.SendKeyboardStateReset(It.IsAny<CancellationToken>()))
        .Callback(() => ResetCount++)
        .Returns(Task.CompletedTask);

      _ctx.Services.AddMudServices();
      _ctx.Services.AddSingleton(Mock.Of<IClipboardManager>());
      _ctx.Services.AddSingleton<IDeviceAccessPermissionsState>(new DeviceAccessPermissionsState(NullLogger<DeviceAccessPermissionsState>.Instance));
      _ctx.Services.AddSingleton<IDeviceState>(deviceState);
      _ctx.Services.AddSingleton<ILogger<InputPopover>>(NullLogger<InputPopover>.Instance);
      _ctx.Services.AddSingleton<IRemoteControlState>(remoteControlState);
      _ctx.Services.AddSingleton(stream.Object);
      _ctx.Services.AddSingleton(new Mock<IHubConnection<IViewerHub>> { DefaultValue = DefaultValue.Mock }.Object);
      _ctx.JSInterop.Mode = JSRuntimeMode.Loose;

      _ctx.Render<MudPopoverProvider>();
      _cut = _ctx.Render<InputPopover>();
    }

    public int ResetCount { get; private set; }

    public List<KeyboardInputMode> SentInputModes { get; } = [];

    public List<SentKey> SentKeys { get; } = [];

    public IReadOnlyList<string> ButtonLabels()
    {
      return [.. _cut.FindAll("button").Select(x => x.TextContent.Trim())];
    }

    public async Task ClickChord(string label)
    {
      var button = _cut.FindAll("button").Single(x => x.TextContent.Trim() == label);
      await _cut.InvokeAsync(() => button.Click());
    }

    public ValueTask DisposeAsync()
    {
      return _ctx.DisposeAsync();
    }

    public void WaitForAssertion(Action assertion)
    {
      _cut.WaitForAssertion(assertion, TimeSpan.FromSeconds(3));
    }
  }
}
