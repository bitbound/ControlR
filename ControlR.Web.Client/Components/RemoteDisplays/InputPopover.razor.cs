namespace ControlR.Web.Client.Components.RemoteDisplays;

public partial class InputPopover : DisposableComponent
{
  private static readonly KeyChord[] _linuxKeyChords =
  [
    new("Super", [], KeyStroke.Meta),
    new("Alt+Tab", [KeyStroke.Alt], KeyStroke.Tab),
  ];

  private static readonly KeyChord[] _macKeyChords =
  [
    new("Cmd+Tab", [KeyStroke.Meta], KeyStroke.Tab),
    new("Cmd+Space", [KeyStroke.Meta], KeyStroke.Space),
  ];

  private static readonly KeyChord[] _windowsKeyChords =
  [
    new("Win", [], KeyStroke.Meta),
    new("Win+R", [KeyStroke.Meta], KeyStroke.R),
    new("Alt+Tab", [KeyStroke.Alt], KeyStroke.Tab),
    new("Ctrl+Shift+Esc", [KeyStroke.Control, KeyStroke.Shift], KeyStroke.Escape),
  ];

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
  public required IHubConnection<IViewerHub> ViewerHub { get; init; }

  private KeyChord[] CurrentKeyChords =>
    DeviceState.TryGetCurrentDevice()?.Platform switch
    {
      SystemPlatform.Windows => _windowsKeyChords,
      SystemPlatform.Linux => _linuxKeyChords,
      SystemPlatform.MacOs => _macKeyChords,
      _ => []
    };

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (firstRender)
    {
      Disposables.AddRange(
        RemoteControlState.OnStateChanged(() => InvokeAsync(StateHasChanged)),
        DeviceAccessPermissionsState.OnStateChanged(() => InvokeAsync(StateHasChanged)),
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

  private async Task HandleKeyChordClicked(KeyChord chord)
  {
    try
    {
      await SendKeyChord(chord);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while sending {KeyChord}.", chord.Label);
      Snackbar.Add($"An error occurred while sending {chord.Label}", Severity.Error);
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

  private async Task ResetRemoteKeyboard(CancellationToken cancellationToken)
  {
    try
    {
      await RemoteControlStream.SendKeyboardStateReset(cancellationToken);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while resetting the remote keyboard state.");
    }
  }

  private async Task SendKeyChord(KeyChord chord)
  {
    if (RemoteControlState.IsViewOnlyEnabled)
    {
      Snackbar.Add("Input is disabled due to view-only mode", Severity.Warning);
      return;
    }

    if (RemoteControlStream.State != System.Net.WebSockets.WebSocketState.Open)
    {
      Snackbar.Add("No active remote session", Severity.Error);
      return;
    }

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var pressedModifiers = new List<KeyStroke>();
    var isComplete = false;

    try
    {
      foreach (var modifier in chord.Modifiers)
      {
        pressedModifiers.Add(modifier);
        if (!await SendStroke(modifier, true, pressedModifiers, cts.Token))
        {
          return;
        }
      }

      isComplete =
        await SendStroke(chord.Key, true, pressedModifiers, cts.Token) &&
        await SendStroke(chord.Key, false, pressedModifiers, cts.Token);
    }
    finally
    {
      // Whatever was pressed is released even when the sequence broke, so a lost session cannot
      // strand a modifier on the remote device.
      for (var i = pressedModifiers.Count - 1; i >= 0; i--)
      {
        var modifier = pressedModifiers[i];
        pressedModifiers.RemoveAt(i);
        await SendStroke(modifier, false, pressedModifiers, cts.Token);
      }

      if (!isComplete)
      {
        await ResetRemoteKeyboard(cts.Token);
        Snackbar.Add($"Could not send {chord.Label}", Severity.Error);
      }
    }
  }

  private async Task<bool> SendStroke(
    KeyStroke stroke,
    bool isPressed,
    IReadOnlyList<KeyStroke> heldModifiers,
    CancellationToken cancellationToken)
  {
    if (RemoteControlStream.State != System.Net.WebSockets.WebSocketState.Open)
    {
      return false;
    }

    // The flags mirror what a browser reports. A modifier's own keydown carries it and its keyup
    // does not.
    var modifiers = new KeyEventModifiersDto(
      heldModifiers.Contains(KeyStroke.Control),
      heldModifiers.Contains(KeyStroke.Shift),
      heldModifiers.Contains(KeyStroke.Alt),
      heldModifiers.Contains(KeyStroke.Meta));

    await RemoteControlStream.SendKeyEvent(
      stroke.Key,
      stroke.Code,
      isPressed,
      RemoteControlState.KeyboardInputMode,
      modifiers,
      cancellationToken);

    return RemoteControlStream.State == System.Net.WebSockets.WebSocketState.Open;
  }

  private sealed record KeyChord(string Label, KeyStroke[] Modifiers, KeyStroke Key);

  private sealed record KeyStroke(string Key, string Code)
  {
    public static readonly KeyStroke Alt = new("Alt", "AltLeft");
    public static readonly KeyStroke Control = new("Control", "ControlLeft");
    public static readonly KeyStroke Escape = new("Escape", "Escape");
    public static readonly KeyStroke Meta = new("Meta", "MetaLeft");
    public static readonly KeyStroke R = new("r", "KeyR");
    public static readonly KeyStroke Shift = new("Shift", "ShiftLeft");
    public static readonly KeyStroke Space = new(" ", "Space");
    public static readonly KeyStroke Tab = new("Tab", "Tab");
  }
}
