using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.SignalR.Client;

namespace ControlR.Web.Client.Components.Pages;

// ReSharper disable once ClassNeverInstantiated.Global
public partial class FlashAssist : ComponentBase, IAsyncDisposable
{
  private static readonly (string Label, RuntimeId Runtime)[] _assistDownloadTargets =
  [
    ("Windows x64", RuntimeId.WinX64),
    ("Windows x86", RuntimeId.WinX86),
    ("Mac Apple Silicon", RuntimeId.MacOsArm64),
    ("Mac Intel", RuntimeId.MacOsX64),
    ("Linux", RuntimeId.LinuxX64)
  ];

  private readonly uint _commandTimeoutSeconds = 30;
  private readonly DisposableCollection _messengerRegistrations = [];
  private readonly CancellationTokenSource _pageCts = new();

  private string? _accessCode;
  private RuntimeId _assistRuntime = RuntimeId.WinX64;
  private bool _isJoining;
  private Guid? _linkedConsentNonce;
  private Guid? _linkedSessionId;
  private Guid? _linkedViewerId;
  private IDisposable? _messengerRegistration;
  private string? _remoteDisplayName;
  private Uri? _serverBaseUri;
  private bool _sessionEndedHandled;
  private AssistPageState _state = AssistPageState.CodeEntry;
  private string? _statusMessage;
  private Severity _statusSeverity = Severity.Info;

  [Inject]
  public required IHubConnection<IAssistHub> AssistHub { get; init; }

  [Inject]
  public required IClipboardManager Clipboard { get; init; }

  [Inject]
  public required IHubConnector HubConnector { get; init; }

  [Inject]
  public required ILogger<FlashAssist> Logger { get; init; }

  [Inject]
  public required IMessenger Messenger { get; init; }

  [Inject]
  public required NavigationManager NavManager { get; init; }

  [Inject]
  public required IRemoteControlState RemoteControlState { get; init; }

  [Inject]
  public required IViewerRemoteControlStream RemoteControlStream { get; init; }

  [Inject]
  public required IScreenWake ScreenWake { get; init; }

  [Inject]
  public required IServerUriResolver ServerUriResolver { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Inject]
  public required IUserPreferencesProvider UserPreferences { get; init; }

  private AssistPageState CurrentState => _state;

  public async ValueTask DisposeAsync()
  {
    _messengerRegistration?.Dispose();
    _messengerRegistrations.Dispose();
    _pageCts.Cancel();
    await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: true);
    _pageCts.Dispose();
  }

  protected override async Task OnInitializedAsync()
  {
    _messengerRegistration = Messenger.Register<DtoReceivedMessage<AssistConsentRespondedDto>>(
      this,
      HandleAssistConsentResponded);

    _messengerRegistrations.AddRange(
      Messenger.Register<DtoReceivedMessage<AssistSessionEndedDto>>(
        this,
        HandleAssistSessionEnded),
      Messenger.Register<HubConnectionStateChangedMessage>(
        this,
        HandleHubConnectionStateChanged));

    // The customer opens the download link on their own device, which may not reach the
    // address this page was loaded from.
    _serverBaseUri = await ServerUriResolver.ResolveBaseUri();

    await base.OnInitializedAsync();
  }

  private static string GetEndReasonMessage(AssistSessionEndedReason reason) =>
    reason switch
    {
      AssistSessionEndedReason.EndedByPeer => "The session was ended by the remote user.",
      AssistSessionEndedReason.PeerDisconnected => "The remote user disconnected.",
      AssistSessionEndedReason.AccessCodeExpired => "The access code expired.",
      AssistSessionEndedReason.SessionExpired => "The session expired.",
      _ => "The session ended."
    };

  private async Task CleanupSession(bool sendCloseStreamingSession, bool removeViewerFromHub)
  {
    RemoteControlState.ConnectionClosedRegistration?.Dispose();
    RemoteControlState.ConnectionClosedRegistration = null;

    if (RemoteControlState.CurrentSession is not null && sendCloseStreamingSession)
    {
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
      await RemoteControlStream.SendCloseStreamingSession(cts.Token);
    }

    // Works for both active and consent-wait teardowns. The joined viewer is tracked by id, which
    // exists before any local session object does. This drops only this technician's row; ending the
    // whole code is the customer's control, not the technician's.
    if (removeViewerFromHub && _linkedSessionId is Guid hubSessionId && _linkedViewerId is Guid hubViewerId)
    {
      try
      {
        // The typed hub proxy cannot take a caller cancellation token, so bound the wait
        // instead. A half-open connection must not stall DisposeAsync indefinitely.
        _ = await AssistHub.Server
          .RemoveAssistViewer(new(hubSessionId, hubViewerId))
          .WaitAsync(TimeSpan.FromSeconds(5));
      }
      catch (Exception ex)
      {
        Logger.LogWarning(ex, "Failed to remove viewer {ViewerId} from assist session {SessionId}.", hubViewerId, hubSessionId);
      }

      _linkedSessionId = null;
      _linkedConsentNonce = null;
      _linkedViewerId = null;
    }

    RemoteControlState.CurrentSession = null;

    await RemoteControlStream.Close();
    await ScreenWake.SetScreenWakeLock(false);
  }

  private async Task CopyAssistDownloadLink(RuntimeId runtime)
  {
    var url = GetAssistDownloadUrl(runtime);

    try
    {
      await Clipboard.SetText(url);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not copy to clipboard. {ex.Message}", Severity.Error);
      return;
    }

    Snackbar.Add("Download link copied to clipboard", Severity.Success);
  }

  private string GetAssistDownloadUrl(RuntimeId runtime)
  {
    var baseUri = _serverBaseUri ?? new Uri(NavManager.BaseUri);
    return new Uri(baseUri, AppConstants.GetAssistDownloadPath(runtime)).ToString();
  }

  private async Task HandleAssistConsentResponded(
    object subscriber,
    DtoReceivedMessage<AssistConsentRespondedDto> message)
  {
    var dto = message.Dto;
    if (_linkedSessionId is not Guid linkedSessionId ||
        _linkedViewerId is not Guid linkedViewerId ||
        dto.SessionId != linkedSessionId ||
        dto.ViewerId != linkedViewerId)
    {
      return;
    }

    if (!dto.Approved || string.IsNullOrWhiteSpace(dto.AccessToken))
    {
      var declineMessage = dto.Reason == AssistConsentRespondedReason.TimedOut
        ? "The remote user did not respond in time."
        : "The remote user declined the connection.";
      _linkedSessionId = null;
      _linkedConsentNonce = null;
      _linkedViewerId = null;
      await InvokeAsync(() =>
      {
        _state = AssistPageState.CodeEntry;
        _statusMessage = declineMessage;
        _statusSeverity = Severity.Warning;
        StateHasChanged();
      });
      return;
    }

    // The relay pairs a responder with a requester on the viewer id, not the assist session id, so
    // the id handed to the relay and stored as the current session has to be the viewer's own. Two
    // technicians on one code get two pairs and two independent input streams.
    await StartRemoteControl(linkedViewerId, dto.AccessToken);
  }

  private async Task HandleAssistSessionEnded(object subscriber, DtoReceivedMessage<AssistSessionEndedDto> message)
  {
    var dto = message.Dto;
    if (_linkedSessionId is not Guid linkedSessionId || dto.SessionId != linkedSessionId)
    {
      return;
    }

    // The relay also reports a closed connection when the session is torn down. Whichever
    // arrives first processes. The hub-provided reason wins over the generic disconnect message.
    if (_sessionEndedHandled)
    {
      return;
    }

    _sessionEndedHandled = true;

    await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: false);

    await InvokeAsync(() =>
    {
      _state = AssistPageState.CodeEntry;
      _statusMessage = GetEndReasonMessage(dto.Reason);
      _statusSeverity = Severity.Info;
      StateHasChanged();
    });
  }

  private async Task HandleCancelClicked()
  {
    // Tell the server directly so the customer's consent prompt closes as a cancel. The ids stay set
    // so CleanupSession below still removes the row, which covers a cancel that raced an approval or
    // failed outright. Clearing them here would strand an Active viewer with live relay credentials.
    if (RemoteControlState.CurrentSession is null &&
        _linkedSessionId is Guid pendingSessionId &&
        _linkedViewerId is Guid pendingViewerId)
    {
      try
      {
        _ = await AssistHub.Server
          .CancelAssistConsent(new(pendingSessionId, pendingViewerId, _linkedConsentNonce ?? Guid.Empty))
          .WaitAsync(TimeSpan.FromSeconds(5));
      }
      catch (Exception ex)
      {
        Logger.LogWarning(ex, "Failed to cancel consent for assist session {SessionId}.", pendingSessionId);
      }
    }

    await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: true);
    _state = AssistPageState.CodeEntry;
    _statusMessage = "Connection request cancelled.";
    _statusSeverity = Severity.Info;
  }

  private async Task HandleCodeKeyDown(KeyboardEventArgs args)
  {
    if (args.Key == "Enter")
    {
      await HandleConnectClicked();
    }
  }

  private async Task HandleConnectClicked()
  {
    if (_isJoining)
    {
      return;
    }

    var code = new string((_accessCode ?? string.Empty).Where(char.IsDigit).ToArray());
    if (code.Length != 9)
    {
      _statusMessage = "Enter the 9-digit access code shown on the customer's screen.";
      _statusSeverity = Severity.Warning;
      return;
    }

    _isJoining = true;
    _sessionEndedHandled = false;
    _statusMessage = null;

    try
    {
      await HubConnector.Connect<IAssistHub>(AppConstants.AssistHubPath, _pageCts.Token);

      var result = await AssistHub.Server.JoinAssistSession(new(code));
      if (!result.IsSuccess || result.Value is null)
      {
        _statusMessage = result.Reason ?? "The code is invalid or no longer active.";
        _statusSeverity = Severity.Error;
        return;
      }

      _linkedSessionId = result.Value.SessionId;
      _linkedViewerId = result.Value.ViewerId;
      _linkedConsentNonce = result.Value.ConsentNonce;
      _remoteDisplayName = "the remote user";
      _state = AssistPageState.WaitingForConsent;
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while joining assist session.");
      _statusMessage = "An error occurred while connecting.";
      _statusSeverity = Severity.Error;
    }
    finally
    {
      _isJoining = false;
      await InvokeAsync(StateHasChanged);
    }
  }

  private async Task HandleConnectionLost()
  {
    await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: true);

    if (_sessionEndedHandled)
    {
      return;
    }

    await InvokeAsync(() =>
    {
      _state = AssistPageState.CodeEntry;
      _statusMessage = "The connection to the remote device was lost.";
      _statusSeverity = Severity.Warning;
      StateHasChanged();
    });
  }

  private async Task HandleDisconnectRequested()
  {
    await CleanupSession(sendCloseStreamingSession: true, removeViewerFromHub: true);

    await InvokeAsync(() =>
    {
      _state = AssistPageState.CodeEntry;
      _statusMessage = "Remote control session disconnected.";
      _statusSeverity = Severity.Info;
      StateHasChanged();
    });
  }

  private async Task HandleFatalStreamingError(string message)
  {
    await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: true);

    await InvokeAsync(() =>
    {
      _state = AssistPageState.CodeEntry;
      _statusMessage = message;
      _statusSeverity = Severity.Error;
      StateHasChanged();
    });
  }

  private async Task HandleHubConnectionStateChanged(object subscriber, HubConnectionStateChangedMessage message)
  {
    // The relay stream only exists once the session is active, so a hub drop during the consent
    // wait would otherwise leave the page spinning over a request the server has abandoned.
    if (_state != AssistPageState.WaitingForConsent || message.NewState == HubConnectionState.Connected)
    {
      return;
    }

    await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: false);

    await InvokeAsync(() =>
    {
      _state = AssistPageState.CodeEntry;
      _statusMessage = "The connection to the server was lost.";
      _statusSeverity = Severity.Warning;
      StateHasChanged();
    });
  }

  private async Task InitializeCaptureSettings() =>
    RemoteControlState.ApplyPreferences(await UserPreferences.GetPreferences());

  private async Task SendCaptureSettings()
  {
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await RemoteControlStream.SendCaptureSettings(RemoteControlState.ToCaptureSettingsDto(), cts.Token);
  }

  private async Task StartRemoteControl(Guid viewerId, string accessToken)
  {
    try
    {
      _state = AssistPageState.Connecting;
      await InvokeAsync(StateHasChanged);

      RemoteControlState.IsBlockUserInputEnabled = false;
      RemoteControlState.IsPrivacyScreenEnabled = false;
      await InitializeCaptureSettings();

      var session = RemoteControlSession.CreateForAssistSession(viewerId);
      var serverUri = new Uri(NavManager.BaseUri).ToWebsocketUri();
      var relayUri = RelayUriBuilder.Build(
        serverUri,
        AppConstants.WebSocketRelayPath,
        session.SessionId,
        accessToken,
        RelayRole.Requester,
        _commandTimeoutSeconds);

      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(_commandTimeoutSeconds));
      RemoteControlState.ConnectionClosedRegistration?.Dispose();
      await RemoteControlStream.Connect(session, relayUri, cts.Token);
      RemoteControlState.ConnectionClosedRegistration = RemoteControlStream.OnClosed(HandleConnectionLost);
      RemoteControlState.CurrentSession = session;
      await SendCaptureSettings();

      await ScreenWake.SetScreenWakeLock(true);

      _state = AssistPageState.Connected;
      _statusMessage = null;
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while starting assist remote control session.");
      await CleanupSession(sendCloseStreamingSession: false, removeViewerFromHub: true);

      _state = AssistPageState.CodeEntry;
      _statusMessage = "An error occurred while connecting to the remote device.";
      _statusSeverity = Severity.Error;
    }
    finally
    {
      await InvokeAsync(StateHasChanged);
    }
  }

  private enum AssistPageState
  {
    CodeEntry,
    Connecting,
    WaitingForConsent,
    Connected
  }
}
