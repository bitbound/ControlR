using ControlR.DesktopClient.Common;
using ControlR.DesktopClient.Common.ServiceInterfaces;
using ControlR.DesktopClient.Common.ServiceInterfaces.Toaster;
using ControlR.DesktopClient.Common.Services;
using ControlR.Libraries.Avalonia.Services;
using ControlR.Libraries.Shared.Extensions;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Libraries.WebSocketRelay.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace ControlR.Assist.Services;

/// <summary>
/// Everything one responder host needs to open its half of a viewer's relay pair.
/// </summary>
public sealed record AssistSessionRequest(
  Uri ServerUri,
  // The key this peer's relay pair is opened on. The relay pairs a responder with a requester on an
  // opaque Guid plus a role, so each viewer needs its own, and the browser side of the same viewer
  // opens the identical id. The assist session id stays on the hub control plane.
  Guid ViewerId,
  string AccessToken,
  string? ViewerDisplayName);

public interface IAssistSessionHostFactory
{
  IHost CreateSessionHost(AssistSessionRequest request);
}

/// <summary>
/// Builds an isolated generic host per session so the capture and input services can use
/// per-session options and stop cleanly when the session ends, without disturbing the app host.
/// </summary>
public sealed class AssistSessionHostFactory(
  ILoggerFactory loggerFactory,
  IUiDispatcher dispatcher,
  IAsyncLock asyncLock,
  IRemoteControlPlatformRegistration platformRegistration) : IAssistSessionHostFactory
{
  private const uint RelayTimeoutSeconds = 30;

  private readonly IAsyncLock _asyncLock = asyncLock;
  private readonly IUiDispatcher _dispatcher = dispatcher;
  private readonly ILoggerFactory _loggerFactory = loggerFactory;
  private readonly IRemoteControlPlatformRegistration _platformRegistration = platformRegistration;

  public IHost CreateSessionHost(AssistSessionRequest request)
  {
    var builder = Host.CreateApplicationBuilder();

    // Route the session host into the logger the app already owns. Building a second sink here
    // would put two writers on the same log file, and without this every ILogger<T> resolved
    // inside the session host, ViewerCommandGate's drops among them, goes only to the console.
    builder.Logging.AddSerilog(Log.Logger);

    builder.AddCommonRemoteControlServices(
      new RemoteControlHostDependencies
      {
        Toaster = new LogToaster(_loggerFactory.CreateLogger<LogToaster>()),
        UserInteraction = new HeadlessUserInteractionService(),
        Consent = new AutoApproveConsentService(),
        Dispatcher = _dispatcher,
        AsyncLock = _asyncLock
      },
      options =>
      {
        // The relay pairs on this id and the viewer stamps its cursor and clipboard DTOs with it, so
        // both sides of one viewer have to carry the viewer id rather than the session id.
        options.SessionId = request.ViewerId;
        options.RequireConsent = false;
        options.NotifyUser = false;
        options.ViewerName = request.ViewerDisplayName;
        options.ViewerConnectionId = null;
        options.WebSocketUri = BuildResponderRelayUri(request);
      },
      options =>
      {
        options.InstanceId = null;
      });

    _platformRegistration.AddPlatformServices(builder);
    WrapViewerCommandHandler(builder.Services);
    builder.ConfigureRemoteControlHostValidation();

    return builder.Build();
  }

  private static Uri BuildResponderRelayUri(AssistSessionRequest request) =>
    RelayUriBuilder.Build(
      request.ServerUri.ToWebsocketUri(),
      AppConstants.WebSocketRelayPath,
      request.ViewerId,
      request.AccessToken,
      RelayRole.Responder,
      RelayTimeoutSeconds);

  // The customer keeps authority over the machine. The real command handler is wrapped so view-only
  // drops input, and block-input/privacy-screen requests never reach it.
  private static void WrapViewerCommandHandler(IServiceCollection services)
  {
    var descriptor = services.Last(x => x.ServiceType == typeof(IRemoteControlViewerCommandHandler));
    var implementationType = descriptor.ImplementationType
                             ?? throw new InvalidOperationException("Expected a concrete viewer command handler.");

    services.Remove(descriptor);
    services.AddSingleton<AssistInputGate>();
    services.AddSingleton<IRemoteControlViewerCommandHandler>(provider =>
    {
      var inner = (IRemoteControlViewerCommandHandler)ActivatorUtilities.CreateInstance(
        provider,
        implementationType);

      return new ViewerCommandGate(
        inner,
        provider.GetRequiredService<AssistInputGate>(),
        provider.GetRequiredService<ILogger<ViewerCommandGate>>());
    });
  }

  private sealed class AutoApproveConsentService : ISessionConsentService
  {
    public Task<bool> RequestConsentAsync(string requesterName, CancellationToken cancellationToken) =>
      // Consent is mediated by the assist control plane before the session host starts.
      Task.FromResult(true);
  }

  // No UI in the assist session host. The consent prompt lives in the assist app's main window.
  private sealed class HeadlessUserInteractionService : IUserInteractionService
  {
    public Task<bool> ShowConsentDialogAsync(string requesterName, CancellationToken cancellationToken) =>
      Task.FromResult(true);
  }
  private sealed class LogToaster(ILogger<LogToaster> logger) : IToaster
  {
    public Task ShowToast(string title, string message, ToastIcon toastIcon, TimeSpan? closeAfter = null)
    {
      logger.LogInformation("Remote toast: {Title} - {Message}", title, message);
      return Task.CompletedTask;
    }

    public Task ShowToast(string title, string message, ToastIcon toastIcon, Func<Task> onClick, TimeSpan? closeAfter = null) =>
      ShowToast(title, message, toastIcon, closeAfter);

    public Task ShowToast(string title, string message, ToastIcon toastIcon, Action onClick, TimeSpan? closeAfter = null) =>
      ShowToast(title, message, toastIcon, closeAfter);
  }
}
