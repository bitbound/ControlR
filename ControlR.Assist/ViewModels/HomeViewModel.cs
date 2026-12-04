using System.Collections.ObjectModel;
using Avalonia.Threading;
using ControlR.Assist.Services;
using ControlR.Libraries.Branding;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace ControlR.Assist.ViewModels;

public sealed partial class HomeViewModel : ViewModelBase, IDisposable
{
  private const int ConnectTimeoutSeconds = 10;
  private const int NewCodeCooldownSeconds = 15;

  private readonly AssistSessionCoordinator _controller;
  private readonly ILogger<HomeViewModel> _logger;
  private readonly INavigationService _navigationService;
  private readonly IAssistSettingsService _settingsService;
  private readonly Dictionary<Guid, AssistViewerRow> _viewerRows = [];

  private string? _activeViewerName;
  private bool _connectCancelledByUser;
  private CancellationTokenSource? _connectCts;

  public HomeViewModel(
    AssistSessionCoordinator controller,
    IAssistSettingsService settingsService,
    INavigationService navigationService,
    ILogger<HomeViewModel> logger)
  {
    _controller = controller;
    _navigationService = navigationService;
    _logger = logger;
    _settingsService = settingsService;
    ServerUrl = BrandingConstants.ControlrServerUrl?.ToString() ?? _settingsService.GetSettings().ServerUrl;
    UrlConfirmed = BrandingConstants.ControlrServerUrl is not null;

    if (BrandingConstants.ControlrServerUrl is null &&
        AssistSessionCoordinator.TryNormalizeServerUri(AssistSettingsService.GetConfiguredServerUrl(), out var configuredUri) &&
        configuredUri is not null)
    {
      ServerUrl = configuredUri.ToString();
      UrlConfirmed = true;
      HasConfiguredServerUrl = true;
    }

    _controller.StateChanged += HandleStateChanged;
    RefreshFromController();
  }

  public string? ActiveViewerName => _activeViewerName;
  public bool CanEditServerUrl => BrandingConstants.ControlrServerUrl is null;

  [ObservableProperty]
  public partial string? Code { get; set; }

  [ObservableProperty]
  public partial string? ConsentEmail { get; set; }

  [ObservableProperty]
  public partial Guid? ConsentViewerId { get; set; }

  [ObservableProperty]
  public partial string? ConsentViewerName { get; set; }

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(NewCodeText))]
  public partial int CooldownSeconds { get; set; }
  public bool IsBusy => State == AssistSessionState.Connecting;
  public bool IsConnectedToServer => State != AssistSessionState.Disconnected;
  public bool IsConsentPending => State == AssistSessionState.PendingConsent;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(NewCodeText))]
  public partial bool IsNewCodeEnabled { get; set; } = true;
  public bool IsSessionActive => State == AssistSessionState.Active;
  public string NewCodeText =>
    IsNewCodeEnabled
      ? Localization.NewCodeButtonText
      : string.Format(Localization.NewCodeCooldownFormat, CooldownSeconds);

  /// <summary>
  /// How many joiners are queued behind the consent prompt on screen, including the one being shown.
  /// </summary>
  public int PendingConsentCount => _controller.PendingConsentCount;

  /// <summary>
  /// Set by the main window to present a modal confirmation. Receives the message and returns
  /// true when the user confirms.
  /// </summary>
  public Func<string, Task<bool>>? RequestConfirmation { get; set; }

  // Which server the customer is serving. The technician's identity stays to their display name, so
  // this is what the secondary-color parenthesis carries.
  public string? ServerHost =>
    AssistSessionCoordinator.TryNormalizeServerUri(ServerUrl, out var uri) && uri is not null
      ? uri.Host
      : null;

  [ObservableProperty]
  public partial string? ServerUrl { get; set; }
  public bool ShowCode =>
    State is AssistSessionState.Ready
      or AssistSessionState.PendingConsent
      or AssistSessionState.Active;
  public bool ShowConnectAction => State == AssistSessionState.Disconnected && (UrlConfirmed || !CanEditServerUrl);

  // The decorated status line replaces the plain one while an active session has a viewer and a
  // server to name.
  public bool ShowConnectedStatus =>
    IsSessionActive
    && Viewers.Count == 1
    && !string.IsNullOrWhiteSpace(ServerHost);
  public bool ShowIdleStatus =>
    State is not (AssistSessionState.Disconnected or AssistSessionState.Connecting)
      && !string.IsNullOrWhiteSpace(StatusMessage)
      && !ShowConnectedStatus;
  public bool ShowStatusAlert => State == AssistSessionState.Disconnected && !string.IsNullOrWhiteSpace(StatusMessage);
  public bool ShowStepCard => ShowUrlEntry || ShowConnectAction || IsBusy;
  public bool ShowTrustNotice => State == AssistSessionState.Disconnected;
  public bool ShowUrlEntry => ShowTrustNotice && CanEditServerUrl && !UrlConfirmed;

  [ObservableProperty]
  public partial AssistSessionState State { get; set; } = AssistSessionState.Disconnected;

  [ObservableProperty]
  public partial string? StatusMessage { get; set; }

  [ObservableProperty]
  public partial bool UrlConfirmed { get; set; }

  /// <summary>
  /// The technicians currently connected, one row each. Consent prompts arrive from anyone, but only
  /// approved viewers appear here.
  /// </summary>
  public ObservableCollection<AssistViewerRow> Viewers { get; } = [];

  /// <summary>
  /// Whether a hosting stack supplied the server URL, which is what lets the app start its handshake
  /// with nobody at the keyboard.
  /// </summary>
  internal bool HasConfiguredServerUrl { get; }

  public void Dispose()
  {
    _controller.StateChanged -= HandleStateChanged;
    _connectCts?.Cancel();
  }

  private static string? FormatCode(string? code) =>
    code is { Length: 9 } formatted
      ? $"{formatted[..3]} {formatted[3..6]} {formatted[6..]}"
      : code;

  [RelayCommand]
  private Task AcceptConsentAsync() => _controller.RespondToConsent(approved: true);

  [RelayCommand]
  private void CancelConnect()
  {
    if (_connectCts is null || _connectCts.IsCancellationRequested)
    {
      return;
    }

    // The coordinator reports a cancellation the same way it reports a give-up, so remember which
    // one this was and keep the timeout wording for the case the user did not ask for.
    _connectCancelledByUser = true;
    _connectCts.Cancel();
  }

  [RelayCommand]
  private void ChangeServer()
  {
    UrlConfirmed = false;
  }

  private async Task<bool> Confirm(string message) =>
    RequestConfirmation is null || await RequestConfirmation.Invoke(message);

  [RelayCommand]
  private Task<bool> ConnectAsync() => RunHandshake(
    ct => _controller.Connect(
      BrandingConstants.ControlrServerUrl?.ToString() ?? ServerUrl ?? string.Empty,
      ct),
    Localization.StatusFailedToConnect);

  [RelayCommand]
  private Task DeclineConsentAsync() => _controller.RespondToConsent(approved: false);

  [RelayCommand]
  private async Task DisconnectAsync()
  {
    if (!await Confirm(Localization.ConfirmDisconnectMessage))
    {
      return;
    }

    await _controller.Disconnect();
  }

  [RelayCommand]
  private async Task EndSessionAsync()
  {
    if (!await Confirm(Localization.ConfirmEndSessionMessage))
    {
      return;
    }

    await _controller.EndSession();
  }

  [RelayCommand(CanExecute = nameof(IsNewCodeEnabled))]
  private async Task GenerateNewCodeAsync()
  {
    IsNewCodeEnabled = false;
    CooldownSeconds = NewCodeCooldownSeconds;

    try
    {
      await _controller.GenerateNewCode();

      for (var remaining = NewCodeCooldownSeconds; remaining > 0; remaining--)
      {
        CooldownSeconds = remaining;
        await Task.Delay(TimeSpan.FromSeconds(1));
      }
    }
    finally
    {
      CooldownSeconds = 0;
      IsNewCodeEnabled = true;
    }
  }

  private void HandleStateChanged() =>
    Dispatcher.UIThread.Post(RefreshFromController, DispatcherPriority.Normal);

  [RelayCommand]
  private void Next()
  {
    if (!AssistSessionCoordinator.TryNormalizeServerUri(ServerUrl, out var normalized) || normalized is null)
    {
      StatusMessage = Localization.StatusInvalidUrl;
      return;
    }

    // Show and persist the scheme://host[:port] form the connect will actually use.
    ServerUrl = normalized.ToString();
    StatusMessage = null;
    UrlConfirmed = true;
  }

  partial void OnStatusMessageChanged(string? value)
  {
    OnPropertyChanged(nameof(ShowStatusAlert));
    OnPropertyChanged(nameof(ShowIdleStatus));
  }

  partial void OnUrlConfirmedChanged(bool value) => RaiseFlowPropertyChanges();

  private void RaiseFlowPropertyChanges()
  {
    OnPropertyChanged(nameof(ShowUrlEntry));
    OnPropertyChanged(nameof(ShowConnectAction));
    OnPropertyChanged(nameof(ShowStepCard));
  }

  private void RefreshFromController()
  {
    State = _controller.State;
    Code = FormatCode(_controller.Code);
    StatusMessage = _controller.StatusMessage;
    ConsentViewerName = _controller.PendingConsentViewerName;
    ConsentViewerId = _controller.PendingConsentViewerId;
    ConsentEmail = _controller.PendingConsentEmail;
    SyncViewerRows();

    // The roster is the record of who is actually connected, so the status line reads from it rather
    // than from a copy of the consent prompt that outlives the viewer it described. The name stays
    // raw so the status line can apply its own mid-sentence placeholder when it is missing.
    var firstViewer = _controller.ActiveViewers.FirstOrDefault();
    _activeViewerName = State == AssistSessionState.Active ? firstViewer?.DisplayName : null;

    OnPropertyChanged(nameof(IsBusy));
    OnPropertyChanged(nameof(PendingConsentCount));
    OnPropertyChanged(nameof(IsConsentPending));
    OnPropertyChanged(nameof(IsConnectedToServer));
    OnPropertyChanged(nameof(IsSessionActive));
    OnPropertyChanged(nameof(ShowCode));
    OnPropertyChanged(nameof(ServerHost));
    OnPropertyChanged(nameof(ShowConnectedStatus));
    OnPropertyChanged(nameof(ShowIdleStatus));
    OnPropertyChanged(nameof(ShowStatusAlert));
    OnPropertyChanged(nameof(ShowStepCard));
    OnPropertyChanged(nameof(ShowTrustNotice));
    RaiseFlowPropertyChanges();
  }

  /// <summary>
  /// Runs one handshake on the coordinator with the shared timeout and the cancellation the Cancel
  /// button drives, so a Connect cannot leave the app stranded in the Connecting state.
  /// </summary>
  private async Task<bool> RunHandshake(
    Func<CancellationToken, Task<bool>> handshake,
    string failedStatusMessage)
  {
    if (_connectCts is not null)
    {
      return false;
    }

    _connectCancelledByUser = false;
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ConnectTimeoutSeconds));
    _connectCts = cts;

    try
    {
      return await handshake(cts.Token);
    }
    catch (OperationCanceledException)
    {
      if (!_connectCancelledByUser)
      {
        _logger.LogError("Connection attempt timed out.");
        StatusMessage = Localization.ConnectionTimedOut;
      }

      return false;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to complete the connection handshake.");
      StatusMessage = failedStatusMessage;
      return false;
    }
    finally
    {
      _connectCts = null;
    }
  }

  [RelayCommand]
  private void ShowAbout() => _navigationService.NavigateTo<AboutViewModel>();

  [RelayCommand]
  private void ShowSettings() => _navigationService.NavigateTo<SettingsViewModel>();

  /// <summary>
  /// Mirrors the coordinator's roster into the on-screen rows. Rows already present are reused and
  /// only re-read their gate, so a view-only toggle repaints one switch instead of the whole list.
  /// </summary>
  private void SyncViewerRows()
  {
    var active = _controller.ActiveViewers;
    var activeIds = active.Select(x => x.ViewerId).ToHashSet();

    // Diff in place so surviving rows keep their positions. The roster projects a concurrent
    // dictionary whose enumeration order is unspecified, so a clear-and-readd would reshuffle the
    // rows under the customer's pointer on every join or leave and repaint the whole list.
    for (var i = Viewers.Count - 1; i >= 0; i--)
    {
      if (!activeIds.Contains(Viewers[i].ViewerId))
      {
        _viewerRows.Remove(Viewers[i].ViewerId);
        Viewers.RemoveAt(i);
      }
    }

    foreach (var info in active)
    {
      if (!_viewerRows.ContainsKey(info.ViewerId))
      {
        var row = new AssistViewerRow(_controller, info);
        _viewerRows[info.ViewerId] = row;
        Viewers.Add(row);
      }
    }

    foreach (var row in Viewers)
    {
      row.Refresh();
    }
  }
}
