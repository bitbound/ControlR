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

  private string? _activeViewerEmail;
  private string? _activeViewerName;
  private bool _connectCancelledByUser;
  private CancellationTokenSource? _connectCts;
  private string? _pendingViewerEmail;
  private string? _pendingViewerName;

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
    _controller.StateChanged += HandleStateChanged;
    RefreshFromController();
  }

  public string? ActiveViewerEmail => _activeViewerEmail;
  public string? ActiveViewerName => _activeViewerName;
  public bool CanEditServerUrl => BrandingConstants.ControlrServerUrl is null;

  [ObservableProperty]
  public partial string? Code { get; set; }

  [ObservableProperty]
  public partial string? ConsentEmail { get; set; }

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

  [ObservableProperty]
  public partial bool IsViewOnly { get; set; }
  public string NewCodeText =>
    IsNewCodeEnabled
      ? Localization.NewCodeButtonText
      : string.Format(Localization.NewCodeCooldownFormat, CooldownSeconds);

  /// <summary>
  /// Set by the main window to present a modal confirmation. Receives the message and returns
  /// true when the user confirms.
  /// </summary>
  public Func<string, Task<bool>>? RequestConfirmationAsync { get; set; }

  [ObservableProperty]
  public partial AssistTenantOption? SelectedTenantOption { get; set; }

  [ObservableProperty]
  public partial string? ServerUrl { get; set; }
  public bool ShowCode =>
    State is AssistSessionState.Ready
      or AssistSessionState.PendingConsent
      or AssistSessionState.Active;
  public bool ShowConnectAction => State == AssistSessionState.Disconnected && (UrlConfirmed || !CanEditServerUrl);

  // Choosing a tenant is what starts the session, so the pick replaces the Connect button.
  public bool ShowConnectButton => ShowConnectAction && !ShowTenantSelection;

  // The decorated status line replaces the plain one while an active session has a viewer email.
  public bool ShowConnectedStatus =>
    IsSessionActive
    && !string.IsNullOrWhiteSpace(ActiveViewerEmail)
    && !string.Equals(ActiveViewerEmail, ActiveViewerName, StringComparison.OrdinalIgnoreCase);

  // The server falls back to the email when the technician has no display name.
  // Showing both then duplicates the same text.
  public bool ShowConsentEmail =>
    !string.IsNullOrWhiteSpace(ConsentEmail)
    && !string.Equals(ConsentEmail, ConsentViewerName, StringComparison.OrdinalIgnoreCase);
  public bool ShowIdleStatus =>
    State is not (AssistSessionState.Disconnected or AssistSessionState.Connecting)
      && !string.IsNullOrWhiteSpace(StatusMessage)
      && !ShowConnectedStatus;
  public bool ShowStatusAlert => State == AssistSessionState.Disconnected && !string.IsNullOrWhiteSpace(StatusMessage);
  public bool ShowStepCard => ShowUrlEntry || ShowConnectAction || IsBusy;

  // Only the coordinator decides a pick is owed, so a server that offers one tenant never shows this.
  public bool ShowTenantSelection => ShowConnectAction && _controller.RequiresTenantChoice;
  public bool ShowTrustNotice => State == AssistSessionState.Disconnected;
  public bool ShowUrlEntry => ShowTrustNotice && CanEditServerUrl && !UrlConfirmed;

  [ObservableProperty]
  public partial AssistSessionState State { get; set; } = AssistSessionState.Disconnected;

  [ObservableProperty]
  public partial string? StatusMessage { get; set; }

  /// <summary>
  /// The tenants the server offered for the connect in progress. Empty until a connect reaches the
  /// offer, which keeps the picker out of the way.
  /// </summary>
  public IReadOnlyList<AssistTenantOption> TenantOptions => _controller.TenantOptions;

  [ObservableProperty]
  public partial bool UrlConfirmed { get; set; }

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
  private Task AcceptConsentAsync() => _controller.RespondToConsentAsync(approved: true);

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

  private async Task<bool> ConfirmAsync(string message) =>
    RequestConfirmationAsync is null || await RequestConfirmationAsync.Invoke(message);

  [RelayCommand]
  private Task<bool> ConnectAsync() => RunHandshakeAsync(
    ct => _controller.ConnectAsync(
      BrandingConstants.ControlrServerUrl?.ToString() ?? ServerUrl ?? string.Empty,
      ct),
    Localization.StatusFailedToConnect);

  [RelayCommand]
  private Task DeclineConsentAsync() => _controller.RespondToConsentAsync(approved: false);

  [RelayCommand]
  private async Task DisconnectAsync()
  {
    if (!await ConfirmAsync(Localization.ConfirmDisconnectMessage))
    {
      return;
    }

    await _controller.DisconnectAsync();
  }

  [RelayCommand]
  private async Task EndSessionAsync()
  {
    if (!await ConfirmAsync(Localization.ConfirmEndSessionMessage))
    {
      return;
    }

    await _controller.EndSessionAsync();
  }

  [RelayCommand(CanExecute = nameof(IsNewCodeEnabled))]
  private async Task GenerateNewCodeAsync()
  {
    IsNewCodeEnabled = false;
    CooldownSeconds = NewCodeCooldownSeconds;

    try
    {
      await _controller.GenerateNewCodeAsync();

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

  partial void OnSelectedTenantOptionChanged(AssistTenantOption? value)
  {
    // The picker has no button of its own, so choosing an entry is the request to save that tenant
    // and create the session. An option already held by the coordinator arrives from a refresh
    // rather than from the user, and must not start another handshake.
    if (value is not null && value.TenantId != _controller.SelectedTenantId)
    {
      SelectTenantCommand.Execute(null);
    }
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
    OnPropertyChanged(nameof(ShowConnectButton));
    OnPropertyChanged(nameof(ShowStepCard));
    OnPropertyChanged(nameof(ShowTenantSelection));
  }

  private void RefreshFromController()
  {
    State = _controller.State;
    Code = FormatCode(_controller.Code);
    StatusMessage = _controller.StatusMessage;
    ConsentViewerName = _controller.PendingConsentViewerName;
    ConsentEmail = _controller.PendingConsentEmail;
    IsViewOnly = _controller.IsViewOnly;

    // Mid-handshake the coordinator has not settled on a tenant yet, and overwriting the entry the
    // user just chose would clear the picker the connecting card is about to hide anyway.
    if (!IsBusy)
    {
      var selectedTenantId = _controller.SelectedTenantId;
      SelectedTenantOption = selectedTenantId is { } tenantId
        ? _controller.TenantOptions.FirstOrDefault(x => x.TenantId == tenantId)
        : null;
    }

    // The controller clears the pending consent fields when the session starts, so cache the
    // viewer identity while consent is pending and reuse it for the active-session status line.
    if (State == AssistSessionState.PendingConsent)
    {
      _pendingViewerName = ConsentViewerName;
      _pendingViewerEmail = ConsentEmail;
    }
    else if (State != AssistSessionState.Active)
    {
      _pendingViewerName = null;
      _pendingViewerEmail = null;
    }

    _activeViewerName = State == AssistSessionState.Active ? _pendingViewerName : null;
    _activeViewerEmail = State == AssistSessionState.Active ? _pendingViewerEmail : null;

    OnPropertyChanged(nameof(IsBusy));
    OnPropertyChanged(nameof(IsConsentPending));
    OnPropertyChanged(nameof(IsConnectedToServer));
    OnPropertyChanged(nameof(IsSessionActive));
    OnPropertyChanged(nameof(ShowCode));
    OnPropertyChanged(nameof(ShowConnectedStatus));
    OnPropertyChanged(nameof(ShowIdleStatus));
    OnPropertyChanged(nameof(ShowStatusAlert));
    OnPropertyChanged(nameof(ShowStepCard));
    OnPropertyChanged(nameof(ShowTrustNotice));
    OnPropertyChanged(nameof(TenantOptions));
    RaiseFlowPropertyChanges();
    OnPropertyChanged(nameof(ShowConsentEmail));
  }

  /// <summary>
  /// Runs one handshake on the coordinator with the shared timeout and the cancellation the Cancel
  /// button drives. Both the Connect button and a tenant pick enter here, so neither can leave the
  /// app stranded in the Connecting state.
  /// </summary>
  private async Task<bool> RunHandshakeAsync(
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

  /// <summary>
  /// Saves the tenant chosen in the picker beside the server and creates the session in it. The
  /// coordinator ignores a pick it did not offer, so this cannot start a session somewhere the
  /// server never named.
  /// </summary>
  [RelayCommand]
  private Task<bool> SelectTenantAsync()
  {
    if (SelectedTenantOption is not { } option || option.TenantId == _controller.SelectedTenantId)
    {
      return Task.FromResult(false);
    }

    return RunHandshakeAsync(
      ct => _controller.ChooseTenantAsync(option.TenantId, ct),
      Localization.StatusSessionCreateFailed);
  }

  [RelayCommand]
  private void SetViewOnly() => _controller.SetViewOnly(IsViewOnly);

  [RelayCommand]
  private void ShowAbout() => _navigationService.NavigateTo<AboutViewModel>();

  [RelayCommand]
  private void ShowSettings() => _navigationService.NavigateTo<SettingsViewModel>();
}
