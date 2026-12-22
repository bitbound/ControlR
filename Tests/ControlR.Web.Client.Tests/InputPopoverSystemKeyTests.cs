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
/// Pins the system key strip in the Input popover: it appears on small viewports only, offers the
/// keys the remote platform needs, and a toggled modifier holds without reaching the wire.
/// </summary>
public class InputPopoverSystemKeyTests
{
  [Fact]
  public async Task AltGrButton_WhenDeviceIsLinux_PressesRightAltAlone()
  {
    await using var host = new Host(SystemPlatform.Linux);
    await host.ClickToggle("AltGr");

    await host.ClickButton("Tab");

    host.WaitForAssertion(() => Assert.Equal(4, host.SentKeys.Count));
    Assert.Equal(
      [
        new SentKey("AltGraph", "AltRight", true, new(false, false, true, false)),
        new SentKey("Tab", "Tab", true, new(false, false, true, false)),
        new SentKey("Tab", "Tab", false, new(false, false, true, false)),
        new SentKey("AltGraph", "AltRight", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
  }

  [Fact]
  public async Task AltGrButton_WhenDeviceIsWindows_PressesLeftControlAndRightAlt()
  {
    await using var host = new Host(SystemPlatform.Windows);
    await host.ClickToggle("AltGr");

    await host.ClickButton("Tab");

    host.WaitForAssertion(() => Assert.Equal(6, host.SentKeys.Count));
    Assert.Equal(
      [
        new SentKey("Control", "ControlLeft", true, new(true, false, false, false)),
        new SentKey("AltGraph", "AltRight", true, new(true, false, true, false)),
        new SentKey("Tab", "Tab", true, new(true, false, true, false)),
        new SentKey("Tab", "Tab", false, new(true, false, true, false)),
        new SentKey("AltGraph", "AltRight", false, new(true, false, false, false)),
        new SentKey("Control", "ControlLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
  }

  [Fact]
  public async Task ModifierButton_WhenToggled_HoldsWithoutSendingAndTurnsOnTheKeyboard()
  {
    await using var host = new Host(SystemPlatform.Windows);

    await host.ClickToggle("Win");

    Assert.Empty(host.SentKeys);
    Assert.True(host.SystemKeys.AreModifiersHeld);
    Assert.True(host.RemoteControlState.IsVirtualKeyboardToggled);
  }

  [Fact]
  public async Task Popover_WhenClosed_DropsHeldModifiersWithoutSending()
  {
    var host = new Host(SystemPlatform.Windows);
    await host.ClickToggle("Win");

    await host.DisposeAsync();

    Assert.Empty(host.SentKeys);
    Assert.False(host.SystemKeys.AreModifiersHeld);
  }

  [Fact]
  public async Task StandardKey_WhenAModifierIsHeld_SendsTheChordAndReleasesTheHold()
  {
    await using var host = new Host(SystemPlatform.Windows);
    await host.ClickToggle("Alt");

    await host.ClickButton("Tab");

    host.WaitForAssertion(() => Assert.Equal(4, host.SentKeys.Count));
    Assert.Equal(
      [
        new SentKey("Alt", "AltLeft", true, new(false, false, true, false)),
        new SentKey("Tab", "Tab", true, new(false, false, true, false)),
        new SentKey("Tab", "Tab", false, new(false, false, true, false)),
        new SentKey("Alt", "AltLeft", false, KeyEventModifiersDto.None),
      ],
      host.SentKeys);
    Assert.False(host.SystemKeys.AreModifiersHeld);
  }

  [Fact]
  public async Task SystemKeyButtons_WhenBreakpointIsDesktop_AreHidden()
  {
    await using var mobile = new Host(SystemPlatform.Windows);
    await using var desktop = new Host(SystemPlatform.Windows, breakpoint: Breakpoint.Lg);

    Assert.Contains("Win", mobile.ButtonLabels());
    Assert.DoesNotContain("Win", desktop.ButtonLabels());
  }

  [Fact]
  public async Task SystemKeyButtons_WhenDeviceIsMac_ShowCmdInsteadOfWin()
  {
    await using var host = new Host(SystemPlatform.MacOs);

    var labels = host.ButtonLabels();

    Assert.Contains("Cmd", labels);
    Assert.DoesNotContain("Win", labels);
    Assert.DoesNotContain("AltGr", labels);
  }

  [Fact]
  public async Task SystemKeyButtons_WhenDeviceIsWindows_ShowToggleAndStandardKeys()
  {
    await using var host = new Host(SystemPlatform.Windows);

    var labels = host.ButtonLabels();

    Assert.Contains("Win", labels);
    Assert.Contains("Shift", labels);
    Assert.Contains("Ctrl", labels);
    Assert.Contains("Alt", labels);
    Assert.Contains("AltGr", labels);
    Assert.Contains("Del", labels);
    Assert.Contains("Esc", labels);
    Assert.Contains("Tab", labels);
  }

  [Fact]
  public async Task SystemKeyButtons_WhenViewOnlyIsEnabled_AreHidden()
  {
    await using var interactive = new Host(SystemPlatform.Windows);
    await using var viewOnly = new Host(SystemPlatform.Windows, isViewOnly: true);

    Assert.Contains("Win", interactive.ButtonLabels());
    Assert.DoesNotContain("Win", viewOnly.ButtonLabels());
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
      LocalIpV4: "10.0.0.10",
      LocalIpV6: "fe80::10",
      Drives: [],
      IsOutdated: false);
  }

  private sealed record SentKey(string Key, string? Code, bool IsPressed, KeyEventModifiersDto Modifiers);

  private sealed class Host : IAsyncDisposable
  {
    private readonly BunitContext _ctx = new();
    private readonly IRenderedComponent<InputPopover> _cut;

    public Host(
      SystemPlatform platform,
      Breakpoint breakpoint = Breakpoint.Xs,
      bool isViewOnly = false)
    {
      var deviceState = new DeviceState(NullLogger<DeviceState>.Instance);
      deviceState.CurrentDevice = CreateDevice(platform);

      RemoteControlState = new RemoteControlState(NullLogger<ObservableState>.Instance);
      RemoteControlState.IsViewOnlyEnabled = isViewOnly;

      var stream = new Mock<IViewerRemoteControlStream> { DefaultValue = DefaultValue.Mock };
      stream.SetupGet(x => x.State).Returns(WebSocketState.Open);
      stream.SetupGet(x => x.IsConnected).Returns(true);
      stream
        .Setup(x => x.SendKeyEvent(
          It.IsAny<string>(),
          It.IsAny<string?>(),
          It.IsAny<bool>(),
          It.IsAny<KeyboardInputMode>(),
          It.IsAny<KeyEventModifiersDto>(),
          It.IsAny<CancellationToken>()))
        .Callback((string key, string? code, bool isPressed, KeyboardInputMode _, KeyEventModifiersDto modifiers, CancellationToken __) =>
          SentKeys.Add(new SentKey(key, code, isPressed, modifiers)))
        .Returns(Task.CompletedTask);

      SystemKeys = new SystemKeyService(stream.Object, RemoteControlState, NullLogger<ObservableState>.Instance);

      var viewport = new Mock<IBrowserViewportService> { DefaultValue = DefaultValue.Mock };
      viewport.Setup(x => x.GetCurrentBreakpointAsync()).ReturnsAsync(breakpoint);

      _ctx.Services.AddMudServices();
      _ctx.Services.AddSingleton(viewport.Object);
      _ctx.Services.AddSingleton(Mock.Of<IClipboardManager>());
      _ctx.Services.AddSingleton<IDeviceAccessPermissionsState>(new DeviceAccessPermissionsState(NullLogger<DeviceAccessPermissionsState>.Instance));
      _ctx.Services.AddSingleton<IDeviceState>(deviceState);
      _ctx.Services.AddSingleton<ILogger<InputPopover>>(NullLogger<InputPopover>.Instance);
      _ctx.Services.AddSingleton<IRemoteControlState>(RemoteControlState);
      _ctx.Services.AddSingleton(stream.Object);
      _ctx.Services.AddSingleton<ISystemKeyService>(SystemKeys);
      _ctx.Services.AddSingleton(new Mock<IHubConnection<IViewerHub>> { DefaultValue = DefaultValue.Mock }.Object);
      _ctx.JSInterop.Mode = JSRuntimeMode.Loose;

      _ctx.Render<MudPopoverProvider>();
      _cut = _ctx.Render<InputPopover>();
    }

    public RemoteControlState RemoteControlState { get; }
    public List<SentKey> SentKeys { get; } = [];
    public SystemKeyService SystemKeys { get; }

    public IReadOnlyList<string> ButtonLabels()
    {
      return [.. _cut.FindAll("button").Select(x => x.TextContent.Trim())];
    }

    public async Task ClickButton(string label)
    {
      var button = _cut.FindAll("button").Single(x => x.TextContent.Trim() == label);
      await _cut.InvokeAsync(() => button.Click());
    }

    public async Task ClickToggle(string label)
    {
      var toggle = _cut.FindAll("button.mud-toggle-item").Single(x => x.TextContent.Trim() == label);
      await _cut.InvokeAsync(() => toggle.Click());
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
