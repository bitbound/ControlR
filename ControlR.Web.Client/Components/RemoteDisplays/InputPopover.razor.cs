namespace ControlR.Web.Client.Components.RemoteDisplays;

public partial class InputPopover : ViewportAwareComponent
{
  private static readonly SystemKeySet _linuxKeys = new(
    Modifiers:
    [
      new("Super", [KeyStroke.Meta]),
      new("Shift", [KeyStroke.Shift]),
      new("Ctrl", [KeyStroke.Control]),
      new("Alt", [KeyStroke.Alt]),
      // Linux AltGr is one key. The right Alt sends ISO_Level3_Shift, and Ctrl+Alt is a different
      // modifier there.
      new("AltGr", [KeyStroke.AltGraph]),
    ],
    StandardKeys:
    [
      new("Del", [KeyStroke.Delete]),
      new("Esc", [KeyStroke.Escape]),
      new("Tab", [KeyStroke.Tab]),
    ]);

  private static readonly SystemKeySet _macKeys = new(
    Modifiers:
    [
      new("Cmd", [KeyStroke.Meta]),
      new("Shift", [KeyStroke.Shift]),
      new("Ctrl", [KeyStroke.Control]),
      new("Opt", [KeyStroke.Alt]),
    ],
    StandardKeys:
    [
      new("Del", [KeyStroke.Delete]),
      new("Esc", [KeyStroke.Escape]),
      new("Tab", [KeyStroke.Tab]),
    ]);

  private static readonly SystemKeySet _windowsKeys = new(
    Modifiers:
    [
      new("Win", [KeyStroke.Meta]),
      new("Shift", [KeyStroke.Shift]),
      new("Ctrl", [KeyStroke.Control]),
      new("Alt", [KeyStroke.Alt]),
      // Windows has no AltGr key. It synthesizes left Ctrl plus right Alt for the layouts that
      // have one.
      new("AltGr", [KeyStroke.Control, KeyStroke.AltGraph]),
    ],
    StandardKeys:
    [
      new("Del", [KeyStroke.Delete]),
      new("Esc", [KeyStroke.Escape]),
      new("Tab", [KeyStroke.Tab]),
    ]);

  private bool _isBlockInputDisabled;

  [Inject]
  public required IClipboardManager ClipboardManager { get; init; }

  [CascadingParameter]
  public Func<Task>? ClosePopover { get; set; }

  [Inject]
  public required IDeviceAccessPermissionsState DeviceAccessPermissionsState { get; init; }

  [Inject]
  public required IDeviceState DeviceState { get; init; }

  [Inject]
  public required ILogger<InputPopover> Logger { get; init; }

  [Inject]
  public required IRemoteControlState RemoteControlState { get; init; }

  [Inject]
  public required IViewerRemoteControlStream RemoteControlStream { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Inject]
  public required ISystemKeyService SystemKeys { get; init; }

  [Inject]
  public required IHubConnection<IViewerHub> ViewerHub { get; init; }

  private SystemKeySet? CurrentKeySet =>
    CurrentBreakpoint > Breakpoint.Sm
      ? null
      : DeviceState.TryGetCurrentDevice()?.Platform switch
      {
        SystemPlatform.Windows => _windowsKeys,
        SystemPlatform.Linux => _linuxKeys,
        SystemPlatform.MacOs => _macKeys,
        _ => null
      };

  private SystemKey[] SelectedModifiers => [.. SystemKeys.HeldModifiers];

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      // Closing the popover drops any held modifiers without sending them.
      SystemKeys.Clear();
    }
    base.Dispose(disposing);
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (firstRender)
    {
      Disposables.AddRange(
        RemoteControlState.OnStateChanged(() => InvokeAsync(StateHasChanged)),
        DeviceAccessPermissionsState.OnStateChanged(() => InvokeAsync(StateHasChanged)),
        SystemKeys.OnStateChanged(() => InvokeAsync(StateHasChanged)),
        RemoteControlStream.RegisterMessageHandler(this, HandleDtoReceived));
    }
    await base.OnAfterRenderAsync(firstRender);
  }

  private async Task HandleBlockInputToggled(bool value)
  {
    try
    {
      if (RemoteControlStream.State != System.Net.WebSockets.WebSocketState.Open)
      {
        Snackbar.Add("No active remote session", Severity.Error);
        return;
      }

      _isBlockInputDisabled = true;
      StateHasChanged();
      Snackbar.Add("Sending block input toggle", Severity.Info);
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
      var result = await RemoteControlStream.SendToggleBlockInput(value, cts.Token);
      if (!result.IsSuccess)
      {
        // A failed answer means no BlockInputResult push will arrive to re-enable the switch.
        _isBlockInputDisabled = false;
        Snackbar.Add("An error occurred while toggling block input", Severity.Error);
        StateHasChanged();
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while toggling block input.");
      Snackbar.Add("An error occurred while toggling block input", Severity.Error);
      _isBlockInputDisabled = false;
      StateHasChanged();
    }
  }

  private async Task HandleDtoReceived(RemoteControlDtoWrapper wrapper)
  {
    try
    {
      switch (wrapper.DtoType)
      {
        case RemoteControlDtoType.BlockInputResult:
          var dto = wrapper.GetPayload<BlockInputResultDto>();
          RemoteControlState.IsBlockUserInputEnabled = dto.FinalState;
          _isBlockInputDisabled = false;
          await InvokeAsync(StateHasChanged);

          if (dto.IsSuccess)
          {
            Snackbar.Add($"Input blocking {(dto.FinalState ? "enabled" : "disabled")}", Severity.Success);
          }
          else
          {
            Snackbar.Add($"Failed to {(dto.FinalState ? "disable" : "enable")} input blocking", Severity.Error);
          }
          break;
        default:
          break;
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while handling received DTO of type {RemoteControlDtoType}.", wrapper.DtoType);
      Snackbar.Add($"An error occurred while handling DTO type {wrapper.DtoType}", Severity.Error);
    }
  }

  private async Task HandleInvokeCtrlAltDelClicked()
  {
    try
    {
      if (RemoteControlState.CurrentSession is not { } currentSession)
      {
        Snackbar.Add("No active remote session", Severity.Error);
        return;
      }

      var invokeResult = await ViewerHub.Server.InvokeCtrlAltDel2(new(
        DeviceState.CurrentDevice.Id,
        currentSession.TargetProcessId,
        currentSession.DesktopSessionType));

      if (!invokeResult.IsSuccess)
      {
        Snackbar.Add($"Failed to send Ctrl+Alt+Del: {invokeResult.Reason}", Severity.Error);
        return;
      }

      Snackbar.Add("Ctrl+Alt+Del sent successfully", Severity.Success);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while invoking Ctrl+Alt+Del.");
      Snackbar.Add("An error occurred while sending Ctrl+Alt+Del", Severity.Error);
    }
  }

  private async Task HandleKeyboardInputModeChanged(KeyboardInputMode mode)
  {
    RemoteControlState.KeyboardInputMode = mode;
  }

  private async Task HandleModifiersChanged(IEnumerable<SystemKey>? values)
  {
    var selected = values?.ToArray() ?? [];

    foreach (var key in selected.Where(x => !SystemKeys.HeldModifiers.Contains(x)))
    {
      SystemKeys.Hold(key);

      // Turning the keyboard on from the action bar would close this popover, so a toggle does it.
      RemoteControlState.IsVirtualKeyboardToggled = true;
    }

    foreach (var key in SystemKeys.HeldModifiers.Where(x => !selected.Contains(x)).ToArray())
    {
      await SystemKeys.Release(key, ComponentClosing);
    }
  }

  private async Task HandleReceiveClipboardClicked()
  {
    try
    {
      if (RemoteControlState.CurrentSession is null)
      {
        Snackbar.Add("No active remote session", Severity.Error);
        return;
      }

      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
      await RemoteControlStream.RequestClipboardText(RemoteControlState.CurrentSession.SessionId, cts.Token);
      var activityResult = await ViewerHub.Server.AddViewerActivity2(new(DeviceAccessActivityNames.ReceiveClipboardText));
      if (!activityResult.IsSuccess)
      {
        Logger.LogWarning("Failed to log ReceiveClipboardText activity: {Reason}", activityResult.Reason);
      }

      if (ClosePopover is not null)
      {
        await ClosePopover();
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while handling clipboard change.");
      Snackbar.Add("An error occurred while receiving clipboard", Severity.Error);
    }
  }

  private async Task HandleSendClipboardClicked()
  {
    try
    {
      var text = await ClipboardManager.GetText();
      if (string.IsNullOrWhiteSpace(text))
      {
        Snackbar.Add("Clipboard is empty", Severity.Warning);
        return;
      }

      if (RemoteControlState.CurrentSession is null)
      {
        Snackbar.Add("No active remote session", Severity.Error);
        return;
      }

      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
      var sendResult = await RemoteControlStream.SendClipboardText(
        text, RemoteControlState.CurrentSession.SessionId, cts.Token);

      if (!sendResult.IsSuccess)
      {
        Snackbar.Add($"Failed to send clipboard: {sendResult.Reason}", Severity.Error);
        return;
      }

      Snackbar.Add("Clipboard sent", Severity.Success);

      var activityResult = await ViewerHub.Server.AddViewerActivity2(new(DeviceAccessActivityNames.SendClipboardText));
      if (!activityResult.IsSuccess)
      {
        Logger.LogWarning("Failed to log SendClipboardText activity: {Reason}", activityResult.Reason);
      }

      if (ClosePopover is not null)
      {
        await ClosePopover();
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while sending clipboard.");
      Snackbar.Add("An error occurred while sending clipboard", Severity.Error);
    }
  }

  private async Task HandleStandardKeyClicked(SystemKey key)
  {
    await SystemKeys.SendKey(key, ComponentClosing);
  }

  private void HandleSystemKeyCaptureToggled(bool isEnabled)
  {
    // Session-only, the same way the keyboard input mode and view mode behave in this popover.
    RemoteControlState.CaptureSystemShortcuts = isEnabled;
  }

  private async Task HandleTypeClipboardClicked()
  {
    try
    {
      var text = await ClipboardManager.GetText();
      if (string.IsNullOrWhiteSpace(text))
      {
        Snackbar.Add("Clipboard is empty", Severity.Warning);
        return;
      }

      Snackbar.Add("Sending clipboard to type", Severity.Info);
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
      await RemoteControlStream.SendTypeText(text, cts.Token);

      if (ClosePopover is not null)
      {
        await ClosePopover();
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while sending clipboard.");
      Snackbar.Add("An error occurred while sending clipboard", Severity.Error);
    }
  }

  private sealed record SystemKeySet(SystemKey[] Modifiers, SystemKey[] StandardKeys);
}
