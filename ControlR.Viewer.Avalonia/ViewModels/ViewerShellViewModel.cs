using System.Net;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ControlR.ApiClient;
using ControlR.ApiClient.Auth;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Avalonia.Controls.Dialogs;
using ControlR.Libraries.Avalonia.Controls.Snackbar;
using ControlR.Libraries.Messenger.Extensions.Messages;
using ControlR.Libraries.Shared.Primitives;
using ControlR.Viewer.Avalonia.ViewModels.Dialogs;
using ControlR.Viewer.Avalonia.Views.Dialogs;
using Microsoft.AspNetCore.SignalR.Client;
using Avalonia.Threading;

namespace ControlR.Viewer.Avalonia.ViewModels;

public interface IViewerShellViewModel : IViewModelBase, INotifyPropertyChanged
{
  string? AlertMessage { get; }
  SnackbarSeverity AlertSeverity { get; }
  HubConnectionState ConnectionState { get; }
  string ConnectionStatus { get; }
  IViewModelBase? CurrentViewModel { get; set; }
  bool HasAlertMessage { get; }
  bool IsConnected { get; }
  bool IsDeviceOffline { get; }
  IAsyncRelayCommand ReconnectCommand { get; }
  bool ShowReconnectButton { get; }
  IRelayCommand ShowVersionCompatibilityCommand { get; }
  Task ReinitializeCurrentView();
}

public partial class ViewerShellViewModel : ViewModelBase<ViewerShell>, IViewerShellViewModel
{
  private readonly IControlrApi _apiClient;
  private readonly IControlrAuthSession _authSession;
  private readonly IChatState _chatState;
  private readonly IDeviceState _deviceState;
  private readonly IDialogProvider _dialogProvider;
  private readonly IViewerHubConnector _hubConnector;
  private readonly ILogger<ViewerShellViewModel> _logger;
  private readonly IMessenger _messenger;
  private readonly INavigationProvider _navigationProvider;
  private readonly ControlrViewerOptions _options;
  private readonly ISnackbar _snackbar;
  private readonly IVersionCompatibilityDialogViewModel _versionCompatibilityDialogViewModel;

  private bool _isShellInitialized;

  public ViewerShellViewModel(
    IControlrApi apiClient,
    IControlrAuthSession authSession,
    IViewerHubConnector hubConnector,
    IMessenger messenger,
    INavigationProvider navigationProvider,
    ISnackbar snackbar,
    IChatState chatState,
    IDeviceState deviceState,
    IDialogProvider dialogProvider,
    IVersionCompatibilityDialogViewModel versionCompatibilityDialogViewModel,
    IOptions<ControlrViewerOptions> options,
    ILogger<ViewerShellViewModel> logger)
  {
    _apiClient = apiClient;
    _authSession = authSession;
    _hubConnector = hubConnector;
    _messenger = messenger;
    _navigationProvider = navigationProvider;
    _snackbar = snackbar;
    _deviceState = deviceState;
    _chatState = chatState;
    _dialogProvider = dialogProvider;
    _versionCompatibilityDialogViewModel = versionCompatibilityDialogViewModel;
    _options = options.Value;
    _logger = logger;

    _navigationProvider.NavigationOccurred += OnNavigationOccurred;
    _authSession.StateChanged += HandleAuthSessionStateChanged;

    Disposables.AddRange(
      new CallbackDisposable(() => _navigationProvider.NavigationOccurred -= OnNavigationOccurred),
      new CallbackDisposable(() => _authSession.StateChanged -= HandleAuthSessionStateChanged),
      _deviceState.OnStateChanged(HandleDeviceStateChanged),
      _messenger.Register<DtoReceivedMessage<DeviceResponseDto>>(this, HandleDeviceDtoReceivedMessage),
      _messenger.Register<DtoReceivedMessage<ChatResponseHubDto>>(this, HandleChatResponseReceived),
      _messenger.Register<HubConnectionStateChangedMessage>(this, HandleHubConnectionStateChanged)
    );
  }

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasAlertMessage))]
  [NotifyPropertyChangedFor(nameof(ShowReconnectButton))]
  public partial string? AlertMessage { get; set; }

  [ObservableProperty]
  public partial SnackbarSeverity AlertSeverity { get; set; } = SnackbarSeverity.Info;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsConnected))]
  [NotifyPropertyChangedFor(nameof(ConnectionStatus))]
  [NotifyPropertyChangedFor(nameof(ShowReconnectButton))]
  public partial HubConnectionState ConnectionState { get; set; }
  public string ConnectionStatus
  {
    get
    {
      return ConnectionState switch
      {
        HubConnectionState.Connected => Resources.Connected,
        HubConnectionState.Connecting => Resources.ConnectionStatus_Connecting,
        HubConnectionState.Reconnecting => Resources.ConnectionStatus_Reconnecting,
        HubConnectionState.Disconnected => Resources.Disconnected,
        _ => Resources.ConnectionStatus_Unknown
      };
    }
  }

  [ObservableProperty]
  public partial IViewModelBase? CurrentViewModel { get; set; }
  public bool HasAlertMessage => !string.IsNullOrWhiteSpace(AlertMessage);
  public bool IsConnected => ConnectionState == HubConnectionState.Connected;
  public bool IsDeviceOffline => _deviceState.TryGetCurrentDevice()?.IsOnline == false;
  public bool ShowReconnectButton =>
    ConnectionState == HubConnectionState.Disconnected && _isShellInitialized;

  public async Task ReinitializeCurrentView()
  {
    if (CurrentViewModel is null)
    {
      return;
    }

    await CurrentViewModel.Initialize(forceReinit: true);
  }

  protected override async Task OnInitializeAsync()
  {
    await base.OnInitializeAsync();

    if (_options.AuthenticationMethod == ViewerAuthenticationMethod.PersonalAccessToken)
    {
      await InitializeViewer();
      return;
    }

    if (_authSession.IsAuthenticated)
    {
      await InitializeViewer();
      return;
    }

    ConnectionState = HubConnectionState.Disconnected;
    OnPropertyChanged(nameof(ConnectionStatus));
    AlertMessage = null;
    AlertSeverity = SnackbarSeverity.Info;
  }

  private async Task ApplyAuthStateChange(ControlrAuthSessionStateChangedEventArgs e)
  {
    switch (e.State)
    {
      case ControlrAuthSessionState.PatConfigured:
      case ControlrAuthSessionState.Authenticated:
        await InitializeViewer();
        break;
      case ControlrAuthSessionState.Expired:
        await DisconnectForUnauthenticated(e.Message);
        break;
      case ControlrAuthSessionState.SignedOut:
        await DisconnectForUnauthenticated(null);
        break;
    }
  }

  private async Task Connect()
  {
    if (!await _hubConnector.Connect())
    {
      _logger.LogWarning("Failed to connect to viewer hub.");
      _snackbar.Add(Resources.ViewerHub_ConnectionFailed, SnackbarSeverity.Error);
      AlertMessage = Resources.ViewerHub_ConnectionFailed;
      AlertSeverity = SnackbarSeverity.Error;
      ConnectionState = HubConnectionState.Disconnected;
      return;
    }

    ConnectionState = HubConnectionState.Connected;
    AlertMessage = null;
  }

  private async Task DisconnectForUnauthenticated(string? message)
  {
    try
    {
      await _hubConnector.Disconnect();
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Viewer hub disconnect during auth state transition failed.");
    }

    ConnectionState = HubConnectionState.Disconnected;
    OnPropertyChanged(nameof(ConnectionStatus));
    AlertMessage = message;
    AlertSeverity = string.IsNullOrWhiteSpace(message)
      ? SnackbarSeverity.Info
      : SnackbarSeverity.Warning;
  }

  private async Task<bool> GetDeviceInfo()
  {
    var apiResult = await _apiClient.Internal.Devices.GetDevice(_options.DeviceId);
    if (apiResult.IsSuccess)
    {
      var device = apiResult.Value;
      _deviceState.CurrentDevice = device;
      return true;
    }

    if (apiResult.StatusCode == HttpStatusCode.Unauthorized)
    {
      AlertMessage = _options.AuthenticationMethod == ViewerAuthenticationMethod.PersonalAccessToken
        ? Resources.UnauthorizedAccessPat
        : Resources.UnauthorizedAccess;
      AlertSeverity = SnackbarSeverity.Error;
      _logger.LogWarning(
        _options.AuthenticationMethod == ViewerAuthenticationMethod.PersonalAccessToken
          ? "Unauthorized access when retrieving device info. Check the provided Personal Access Token."
          : "Unauthorized access when retrieving device info. Check the current interactive login session.");

      _snackbar.Add(Resources.UnauthorizedAccess, SnackbarSeverity.Error);
      return false;
    }

    AlertMessage = string.Format(Resources.DeviceInfo_RetrievalFailedDetails, apiResult.ToString());
    AlertSeverity = SnackbarSeverity.Error;

    _logger.LogWarning("Failed to retrieve device info. Details: {ApiResult}", apiResult);
    _snackbar.Add(Resources.DeviceInfo_RetrievalFailed, SnackbarSeverity.Error);
    return false;
  }

  private async void HandleAuthSessionStateChanged(object? sender, ControlrAuthSessionStateChangedEventArgs e)
  {
    try
    {
      await Dispatcher.UIThread.InvokeAsync(async () => await ApplyAuthStateChange(e));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error handling auth session state changes for viewer shell.");
    }
  }

  private async Task HandleChatResponseReceived(object subscriber, DtoReceivedMessage<ChatResponseHubDto> message)
  {
    _logger.LogInformation(
      "Received chat response for session {SessionId} from {Sender}.",
      message.Dto.SessionId,
      message.Dto.SenderUsername);

    var response = message.Dto;

    if (response.SessionId != _chatState.SessionId)
    {
      return;
    }

    var chatMessage = new ChatMessage
    {
      Message = response.Message,
      SenderName = response.SenderUsername,
      Timestamp = response.Timestamp,
      IsFromViewer = false,
      Kind = response.Kind
    };

    _chatState.ChatMessages.Add(chatMessage);
    if (Dispatcher.UIThread.CheckAccess())
    {
      await _chatState.NotifyStateChanged();
    }
    else
    {
      await Dispatcher.UIThread.InvokeAsync(_chatState.NotifyStateChanged);
    }
  }

  private async Task HandleDeviceDtoReceivedMessage(object subscriber, DtoReceivedMessage<DeviceResponseDto> message)
  {
    try
    {
      if (message.Dto.Id != _options.DeviceId)
      {
        return;
      }

      _deviceState.CurrentDevice = message.Dto;

      if (!message.Dto.IsOnline)
      {
        AlertMessage = Resources.ViewerShell_DeviceOffline;
        AlertSeverity = SnackbarSeverity.Warning;
        _snackbar.Add(Resources.ViewerShell_AgentWentOffline, SnackbarSeverity.Warning);
        return;
      }

      if (AlertMessage == Resources.ViewerShell_DeviceOffline)
      {
        AlertMessage = null;
        AlertSeverity = SnackbarSeverity.Info;
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error handling device DTO received message.");
    }
  }

  private async Task HandleDeviceStateChanged()
  {
    if (Dispatcher.UIThread.CheckAccess())
    {
      OnPropertyChanged(nameof(IsDeviceOffline));
    }
    else
    {
      await Dispatcher.UIThread.InvokeAsync(() => OnPropertyChanged(nameof(IsDeviceOffline)));
    }
  }

  private Task HandleHubConnectionStateChanged(object subscriber, HubConnectionStateChangedMessage message)
  {
    ConnectionState = message.NewState;
    return Task.CompletedTask;
  }

  private async Task InitializeViewer()
  {
    try
    {
      if (_options.AuthenticationMethod == ViewerAuthenticationMethod.InteractiveBearer && !_authSession.IsAuthenticated)
      {
        ConnectionState = HubConnectionState.Disconnected;
        AlertMessage = null;
        AlertSeverity = SnackbarSeverity.Info;
        return;
      }

      if (IsConnected)
      {
        return;
      }

      ConnectionState = HubConnectionState.Connecting;
      OnPropertyChanged(nameof(ConnectionStatus));
      AlertMessage = null;
      AlertSeverity = SnackbarSeverity.Info;

      if (!await GetDeviceInfo())
      {
        ConnectionState = HubConnectionState.Disconnected;
        return;
      }

      await Connect();
      await ReinitializeCurrentView();
    }
    finally
    {
      _isShellInitialized = true;
      OnPropertyChanged(nameof(ConnectionState));
      OnPropertyChanged(nameof(ShowReconnectButton));
    }
  }

  private void OnNavigationOccurred(IViewModelBase? viewModel)
  {
    CurrentViewModel = viewModel;
  }

  [RelayCommand]
  private async Task Reconnect()
  {
    try
    {
      await _hubConnector.Disconnect();
      ConnectionState = HubConnectionState.Disconnected;
      await InitializeViewer();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error reconnecting to viewer hub.");
      _snackbar.Add(Resources.ViewerHub_ReconnectFailed, SnackbarSeverity.Error);
      AlertMessage = Resources.ViewerHub_ReconnectFailed;
      AlertSeverity = SnackbarSeverity.Error;
      return;
    }
  }

  [RelayCommand]
  private void ShowVersionCompatibility()
  {
    _dialogProvider.Show<IVersionCompatibilityDialogViewModel, VersionCompatibilityDialogView>(
      Resources.VersionCompatibility_Title,
      _versionCompatibilityDialogViewModel,
      maxWidth: 520);
  }
}
