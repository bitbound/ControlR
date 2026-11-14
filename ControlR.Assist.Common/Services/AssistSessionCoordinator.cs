using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Signalr.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ControlR.Assist.Services;

public enum AssistSessionState
{
  Disconnected,
  Connecting,
  Ready,
  PendingConsent,
  Active
}

/// <summary>
/// One tenant the server offered for the connect in progress.
/// </summary>
/// <param name="TenantId">The tenant a session is created in when this entry is chosen.</param>
/// <param name="Name">The display name the server publishes, which it may omit.</param>
public sealed record AssistTenantOption(Guid TenantId, string? Name)
{
  /// <summary>
  /// What the tenant picker shows for this entry. The server is not required to name a tenant, so
  /// the id stands in when the name is missing.
  /// </summary>
  public string DisplayText => string.IsNullOrWhiteSpace(Name) ? TenantId.ToString() : Name;
}

/// <summary>
/// A viewer this app is currently serving, for the list the customer manages.
/// </summary>
/// <param name="ViewerId">The id the server issued for this join, which also keys the relay pair.</param>
/// <param name="DisplayName">What the viewer's account carries as a name, which may be missing.</param>
/// <param name="Email">The viewer's email, which the server falls back to for display.</param>
/// <param name="IsViewOnly">Whether the customer has this viewer pinned to watching only.</param>
public sealed record AssistViewerInfo(
  Guid ViewerId,
  string? DisplayName,
  string? Email,
  bool IsViewOnly);

/// <summary>
/// Drives the assist lifecycle: hub connection, one-time code, consent, and the per-session
/// capture host. All state mutations run serially on a single background work queue, and hub
/// event handlers only post to that queue. The SignalR receive loop is never blocked waiting on
/// a lock that a queue item holds while awaiting a hub response, which is the cycle that used to
/// wedge the app when a session was ended.
/// </summary>
public sealed class AssistSessionCoordinator : IAsyncDisposable
{
  private static readonly TimeSpan _invokeTimeout = TimeSpan.FromSeconds(15);
  private static readonly TimeSpan _queueDrainTimeout = TimeSpan.FromSeconds(5);

  /// <summary>
  /// Joiners waiting on the customer's answer, in arrival order. The front entry is the one the
  /// consent modal shows.
  /// </summary>
  private readonly List<PendingConsentPrompt> _consentPrompts = [];

  /// <summary>
  /// Viewers whose answer has already been sent. The modal stays up until the server's start push
  /// arrives, so without this a second click would reach the server as "no longer pending" and tear
  /// down the session the customer just approved.
  /// </summary>
  private readonly HashSet<Guid> _consentResponsesSent = [];
  private readonly IHubConnection<IAssistHub> _hubConnection;
  private readonly ILogger<AssistSessionCoordinator> _logger;
  private readonly Task _queueLoop;
  private readonly IAssistSessionHostFactory _sessionHostFactory;
  private readonly ConcurrentDictionary<Guid, SessionResponder> _sessionHosts = [];
  private readonly IAssistSettingsService _settingsService;
  private readonly IAssistTenantListService _tenantListService;
  private readonly Channel<Func<Task>> _workQueue = Channel.CreateUnbounded<Func<Task>>();

  private Guid? _activeSessionId;
  private Uri? _connectedServerUri;
  private IReadOnlyList<AssistTenantOption> _offeredTenants = [];
  private Uri? _pendingServerUri;
  private bool _suppressConnectionLost;

  public AssistSessionCoordinator(
    IHubConnection<IAssistHub> hubConnection,
    IAssistSessionHostFactory sessionHostFactory,
    IAssistSettingsService settingsService,
    IAssistTenantListService tenantListService,
    ILogger<AssistSessionCoordinator> logger)
  {
    _hubConnection = hubConnection;
    _sessionHostFactory = sessionHostFactory;
    _settingsService = settingsService;
    _tenantListService = tenantListService;
    _logger = logger;
    _queueLoop = Task.Run(ProcessQueueAsync);
  }

  public event Action? StateChanged;

  /// <summary>
  /// One id per responder this app is currently hosting, which is also the key that viewer's relay
  /// pair is opened on.
  /// </summary>
  public IReadOnlyList<AssistViewerInfo> ActiveViewers =>
    [.. _sessionHosts.Select(x => new AssistViewerInfo(
      x.Key,
      x.Value.ViewerName,
      x.Value.Email,
      x.Value.Host.Services.GetService<AssistInputGate>() is { } gate && gate.IsViewOnly))];
  public string? Code { get; private set; }

  /// <summary>
  /// How many joiners are waiting behind the prompt on screen.
  /// </summary>
  public int PendingConsentCount => _consentPrompts.Count;

  /// <summary>
  /// The consent prompt the customer is looking at. Prompts queue, because the customer approves
  /// every joiner in their own round trip, so these describe the front entry rather than the only one.
  /// </summary>
  public string? PendingConsentEmail { get; private set; }

  public Guid? PendingConsentNonce { get; private set; }
  public Guid? PendingConsentViewerId { get; private set; }
  public string? PendingConsentViewerName { get; private set; }
  public Guid? PendingSessionId { get; private set; }

  /// <summary>
  /// True when the server offered more than one tenant and none of them was already chosen, so the
  /// connect is parked until <see cref="ChooseTenantAsync(Guid, CancellationToken)"/> supplies one.
  /// Only that state raises the flag, which is what keeps a single-tenant server from ever prompting.
  /// </summary>
  public bool RequiresTenantChoice { get; private set; }
  public Guid? SelectedTenantId { get; private set; }
  public AssistSessionState State { get; private set; } = AssistSessionState.Disconnected;
  public string? StatusMessage { get; private set; }

  /// <summary>
  /// The tenants the server offered for the connect in progress, empty before a connect reaches the
  /// offer. Feeds the picker the user chooses from when
  /// <see cref="RequiresTenantChoice"/> is set.
  /// </summary>
  public IReadOnlyList<AssistTenantOption> TenantOptions => _offeredTenants;

  /// <summary>
  /// A short, non-personal tag for telling viewers apart when their display name is missing. The full
  /// id still keys every action, so this is only a label for the customer to read.
  /// </summary>
  public static string ShortViewerId(Guid viewerId) => viewerId.ToString()[..8];

  /// <summary>
  /// Normalizes user-entered server input to scheme://host[:port]. Bare hostnames get an https://
  /// prefix. The host must be a plausible hostname (dotted), localhost, or an IP address, and any
  /// path, query, or fragment is dropped.
  /// </summary>
  public static bool TryNormalizeServerUri(string? input, out Uri? serverUri)
  {
    serverUri = null;

    var candidate = (input ?? string.Empty).Trim();
    if (candidate.Length == 0 || candidate.Any(char.IsWhiteSpace))
    {
      return false;
    }

    if (!candidate.Contains("://"))
    {
      candidate = $"https://{candidate}";
    }

    if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) ||
        (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
    {
      return false;
    }

    string host;
    try
    {
      // Throws for inputs like "http://" that parse but carry an empty host.
      host = parsed.Host;
    }
    catch (InvalidOperationException)
    {
      return false;
    }

    if (!IsPlausibleHost(host))
    {
      return false;
    }

    serverUri = new UriBuilder(parsed.Scheme, host, parsed.Port).Uri;
    return true;
  }

  /// <summary>
  /// Chooses one of the offered tenants for the connect that is parked on
  /// <see cref="RequiresTenantChoice"/>, saves it beside the server, and creates the session.
  /// </summary>
  /// <returns>
  /// False when no connect is waiting on a choice, or when <paramref name="tenantId"/> is not one of
  /// the tenants the server offered. In both cases the picker stays up and no session exists.
  /// </returns>
  public Task<bool> ChooseTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
    EnqueueAsync(() => ChooseTenantCoreAsync(tenantId, cancellationToken));

  public Task<bool> ConnectAsync(string serverUrl, CancellationToken cancellationToken) =>
    EnqueueAsync(() => ConnectCoreAsync(serverUrl, cancellationToken));

  public Task DisconnectAsync() => EnqueueAsync(DisconnectCoreAsync);

  public async ValueTask DisposeAsync()
  {
    _workQueue.Writer.TryComplete();

    try
    {
      await _queueLoop.WaitAsync(_queueDrainTimeout).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Assist work queue did not drain before shutdown.");
    }

    await StopAllSessionHostsAsync().ConfigureAwait(false);
    _suppressConnectionLost = true;
    await _hubConnection.DisposeAsync().ConfigureAwait(false);
  }

  public Task EndSessionAsync() => EnqueueAsync(EndSessionCoreAsync);

  public Task GenerateNewCodeAsync() => EnqueueAsync(GenerateNewCodeCoreAsync);

  public Task HandleConnectionLost()
  {
    Post(HandleConnectionLostCoreAsync);
    return Task.CompletedTask;
  }

  public Task HandleConsentCancelled(AssistConsentCancelledDto dto)
  {
    Post(() => HandleConsentCancelledCoreAsync(dto));
    return Task.CompletedTask;
  }

  public Task HandleConsentRequested(AssistConsentRequestedDto dto)
  {
    Post(() => HandleConsentRequestedCoreAsync(dto));
    return Task.CompletedTask;
  }

  public Task HandleConsentTimedOut(AssistConsentTimedOutDto dto)
  {
    Post(() => HandleConsentTimedOutCoreAsync(dto));
    return Task.CompletedTask;
  }

  public Task HandleReconnected()
  {
    Post(HandleReconnectedCoreAsync);
    return Task.CompletedTask;
  }

  public Task HandleSessionEnded(AssistSessionEndedDto dto)
  {
    Post(() => HandleSessionEndedCoreAsync(dto));
    return Task.CompletedTask;
  }

  public Task HandleSessionStarted(AssistSessionStartedDto dto)
  {
    Post(() => HandleSessionStartedCoreAsync(dto));
    return Task.CompletedTask;
  }

  /// <summary>
  /// Retires one viewer the server removed, either because the customer ended that pairing or because
  /// that viewer's connection went away. Everyone else keeps their session and the code stays put.
  /// </summary>
  public Task HandleViewerEndedAsync(AssistViewerEndedDto dto)
  {
    Post(() => HandleViewerEndedCoreAsync(dto));
    return Task.CompletedTask;
  }

  /// <summary>
  /// Whether the customer has this one viewer pinned to view-only. Each viewer carries its own gate,
  /// because a session-wide switch would let the first viewer's mode silently govern everyone who
  /// joins after them.
  /// </summary>
  public bool IsViewOnly(Guid viewerId) =>
    _sessionHosts.TryGetValue(viewerId, out var responder) &&
    responder.Host.Services.GetService<AssistInputGate>() is { } gate &&
    gate.IsViewOnly;

  public Task RemoveViewerAsync(Guid viewerId) => EnqueueAsync(() => RemoveViewerCoreAsync(viewerId));

  /// <summary>
  /// Answers the consent prompt the customer is looking at, which is the one at the front of the
  /// queue. Everyone else keeps waiting for their own round trip.
  /// </summary>
  public Task RespondToConsentAsync(bool approved) => EnqueueAsync(() =>
  {
    if (_consentPrompts.FirstOrDefault() is not { } prompt)
    {
      _logger.LogWarning("Ignoring the consent response because no consent is pending.");
      return Task.CompletedTask;
    }

    return RespondToConsentCoreAsync(prompt.ViewerId, approved);
  });

  public void SetViewOnly(Guid viewerId, bool enabled)
  {
    if (!_sessionHosts.TryGetValue(viewerId, out var responder) ||
        responder.Host.Services.GetService<AssistInputGate>() is not { } gate)
    {
      return;
    }

    gate.IsViewOnly = enabled;
    _logger.LogInformation(
      "Customer {State} view-only mode for viewer {ViewerId}.",
      enabled ? "enabled" : "disabled",
      viewerId);
    RaiseStateChanged();
  }

  private static string GetEndReasonMessage(AssistSessionEndedReason reason) =>
    reason switch
    {
      AssistSessionEndedReason.EndedByPeer => Localization.StatusEndedByTechnician,
      AssistSessionEndedReason.PeerDisconnected => Localization.StatusTechnicianDisconnected,
      AssistSessionEndedReason.AccessCodeExpired => Localization.StatusAccessCodeExpired,
      AssistSessionEndedReason.SessionExpired => Localization.StatusSessionExpired,
      _ => Localization.StatusSessionEnded
    };

  private static bool IsPlausibleHost(string host)
  {
    if (host.Length == 0)
    {
      return false;
    }

    if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        IPAddress.TryParse(host, out _))
    {
      return true;
    }

    // Reject bare labels such as "sdf" that Uri parses happily but that can never resolve.
    var dotIndex = host.IndexOf('.');
    return dotIndex > 0 && dotIndex < host.Length - 1;
  }

  private async Task<bool> ChooseTenantCoreAsync(Guid tenantId, CancellationToken cancellationToken)
  {
    if (!RequiresTenantChoice || _pendingServerUri is not { } serverUri)
    {
      return false;
    }

    if (!_offeredTenants.Any(x => x.TenantId == tenantId))
    {
      // Only a tenant the server named may start a session. A pick that is not on the offer list
      // leaves the picker up rather than asking the server to create a session in a tenant nobody
      // chose.
      _logger.LogWarning(
        "Ignored the selection of tenant {TenantId}, which {ServerUri} did not offer.",
        tenantId,
        serverUri);
      return false;
    }

    return await ConnectAndCreateSessionAsync(serverUri, tenantId, cancellationToken).ConfigureAwait(false);
  }

  private void ClearTenantChoice()
  {
    RequiresTenantChoice = false;
    SelectedTenantId = null;
    _offeredTenants = [];
    _pendingServerUri = null;
  }

  private async Task<bool> ConnectAndCreateSessionAsync(
    Uri serverUri,
    Guid tenantId,
    CancellationToken cancellationToken)
  {
    SetState(AssistSessionState.Connecting, Localization.StatusConnecting);

    // Connect replaces any previous connection, and that raises Closed. Suppress the loss report
    // while we are the ones replacing it.
    _suppressConnectionLost = true;

    bool connected;
    var cancelled = false;
    try
    {
      connected = await _hubConnection.Connect(
        // The typed client uses this Uri as the hub address as-is, so it needs the hub path and
        // not the server base. Negotiate against the base answers 405.
        new Uri(serverUri, AppConstants.AssistHubPath),
        autoRetry: true,
        cancellationToken: cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      // An unresponsive server keeps the hub retrying until the caller gives up. Without this the
      // cancellation escapes and leaves the app sitting in the Connecting state with no way out.
      connected = false;
      cancelled = true;
    }
    finally
    {
      _suppressConnectionLost = false;
    }

    if (!connected)
    {
      // The picker is retired with the connection attempt, so the next connect re-reads the offer
      // instead of reusing a list that may have changed while the server was unreachable.
      ClearTenantChoice();
      StatusMessage = cancelled ? Localization.StatusConnectCancelled : Localization.StatusUnreachable;
      SetState(AssistSessionState.Disconnected);
      RaiseStateChanged();
      return false;
    }

    var savedSettings = _settingsService.GetSettings();
    savedSettings.ServerUrl = serverUri.ToString();
    savedSettings.TenantId = tenantId;

    // The connect already succeeded, so the server is worth recording even if the caller gave up
    // on the rest of the handshake. A cancellable save is another way to strand the Connecting state.
    await _settingsService.SaveAsync(savedSettings, CancellationToken.None).ConfigureAwait(false);

    RequiresTenantChoice = false;
    SelectedTenantId = tenantId;
    _pendingServerUri = null;
    _connectedServerUri = serverUri;
    var created = await CreateSessionAsync(cancellationToken).ConfigureAwait(false);
    if (!created)
    {
      _suppressConnectionLost = true;
      await _hubConnection.DisposeAsync().ConfigureAwait(false);
      _connectedServerUri = null;
      SelectedTenantId = null;
      SetState(AssistSessionState.Disconnected);
      RaiseStateChanged();
      return false;
    }

    return true;
  }

  private async Task<bool> ConnectCoreAsync(string serverUrl, CancellationToken cancellationToken)
  {
    if (!TryNormalizeServerUri(serverUrl, out var serverUri) || serverUri is null)
    {
      StatusMessage = Localization.StatusInvalidUrl;
      RaiseStateChanged();
      return false;
    }

    // A previous attempt can be parked on a pick for a different server, so every connect starts
    // from an unoffered slate.
    ClearTenantChoice();
    SetState(AssistSessionState.Connecting, Localization.StatusConnecting);

    IReadOnlyList<AssistTenantOption>? offered;
    try
    {
      offered = await FetchTenantOptionsAsync(serverUri, cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      // The hub connect swallows cancellation for the same reason. Letting it escape here strands
      // the app in the Connecting state with nothing left to cancel.
      StatusMessage = Localization.StatusConnectCancelled;
      SetState(AssistSessionState.Disconnected);
      RaiseStateChanged();
      return false;
    }

    if (offered is null || offered.Count == 0)
    {
      // The offer names the tenant a session is created in, so a server that will not answer for it,
      // or answers with nothing to pick, has nothing to connect to.
      StatusMessage = offered is null
        ? Localization.StatusTenantListUnavailable
        : Localization.StatusNoTenantsOffered;
      SetState(AssistSessionState.Disconnected);
      RaiseStateChanged();
      return false;
    }

    _offeredTenants = offered;

    if (offered.Count == 1)
    {
      // One tenant to pick is not a question worth asking.
      return await ConnectAndCreateSessionAsync(
        serverUri,
        offered[0].TenantId,
        cancellationToken).ConfigureAwait(false);
    }

    if (GetSavedTenantId(serverUri) is { } savedTenantId &&
        offered.Any(x => x.TenantId == savedTenantId))
    {
      // Reconnecting to a server that still offers the saved tenant stays prompt-free.
      return await ConnectAndCreateSessionAsync(
        serverUri,
        savedTenantId,
        cancellationToken).ConfigureAwait(false);
    }

    // A saved tenant the server stopped offering is dropped rather than sent, and the picker is what
    // names the tenant from here. Nothing has connected yet, so there is no session to tear down.
    RequiresTenantChoice = true;
    SelectedTenantId = null;
    _pendingServerUri = serverUri;
    StatusMessage = null;
    SetState(AssistSessionState.Disconnected);
    RaiseStateChanged();
    return false;
  }

  private async Task<bool> CreateSessionAsync(CancellationToken cancellationToken)
  {
    var created = await CreateSessionCoreAsync(cancellationToken).ConfigureAwait(false);
    RaiseStateChanged();
    return created;
  }

  private async Task<bool> CreateSessionCoreAsync(
    CancellationToken cancellationToken,
    string? statusMessage = null)
  {
    if (SelectedTenantId is not { } tenantId)
    {
      // Every session belongs to a tenant the connect settled on. Reaching this means a path opened
      // a session without one, which the server would reject as an unknown tenant regardless.
      Code = null;
      _activeSessionId = null;
      StatusMessage = Localization.StatusSessionCreateFailed;
      SetState(AssistSessionState.Disconnected);
      return false;
    }

    var result = await InvokeHubAsync(
      ct => _hubConnection.Server.CreateAssistSession(new CreateAssistSessionRequestDto(tenantId)),
      () => HubResult.Fail<CreateAssistSessionResponseDto>(Localization.StatusUnreachable));
    if (!result.IsSuccess || result.Value is null)
    {
      Code = null;
      _activeSessionId = null;
      StatusMessage = result.Reason ?? Localization.StatusSessionCreateFailed;
      SetState(AssistSessionState.Disconnected);
      return false;
    }

    Code = result.Value.Code;
    _activeSessionId = result.Value.SessionId;
    StatusMessage = statusMessage;
    SetState(AssistSessionState.Ready);
    return true;
  }

  private async Task DisconnectCoreAsync()
  {
    await EndCurrentSessionAsync().ConfigureAwait(false);
    await StopAllSessionHostsAsync().ConfigureAwait(false);
    _suppressConnectionLost = true;
    await _hubConnection.DisposeAsync().ConfigureAwait(false);
    _connectedServerUri = null;
    Code = null;
    ClearTenantChoice();
    ClearConsentPrompts();
    StatusMessage = null;
    SetState(AssistSessionState.Disconnected);
    RaiseStateChanged();
  }

  private async Task EndCurrentSessionAsync()
  {
    if (_activeSessionId is not Guid sessionId)
    {
      return;
    }

    _ = await InvokeHubAsync(
      ct => _hubConnection.Server.EndAssistSession(new(sessionId)),
      () => HubResult.Fail(Localization.StatusUnreachable));
    _activeSessionId = null;
  }

  private async Task EndSessionCoreAsync()
  {
    if (State != AssistSessionState.Active)
    {
      return;
    }

    // End on the server while the relay is still up so the technician reliably receives the
    // "ended by remote user" notification before the relay drop arrives.
    await EndCurrentSessionAsync().ConfigureAwait(false);
    await StopAllSessionHostsAsync().ConfigureAwait(false);
    ClearConsentPrompts();
    await CreateSessionCoreAsync(CancellationToken.None, Localization.StatusSessionEnded).ConfigureAwait(false);
    RaiseStateChanged();
  }

  private Task EnqueueAsync(Func<Task> work) => EnqueueAsync<object?>(async () =>
  {
    await work().ConfigureAwait(false);
    return null;
  });

  private Task<T> EnqueueAsync<T>(Func<Task<T>> work)
  {
    var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

    if (!_workQueue.Writer.TryWrite(async () =>
    {
      try
      {
        tcs.SetResult(await work().ConfigureAwait(false));
      }
      catch (Exception ex)
      {
        tcs.SetException(ex);
        throw;
      }
    }))
    {
      tcs.SetException(new ObjectDisposedException(nameof(AssistSessionCoordinator)));
    }

    return tcs.Task;
  }

  /// <summary>
  /// Reads the tenants <paramref name="serverUri"/> offers for an unauthenticated caller. Null means
  /// the server could not be asked, which is a different thing to tell the user than a server that
  /// answers with an empty offer.
  /// </summary>
  private async Task<IReadOnlyList<AssistTenantOption>?> FetchTenantOptionsAsync(
    Uri serverUri,
    CancellationToken cancellationToken)
  {
    var result = await _tenantListService.GetTenantsAsync(serverUri, cancellationToken).ConfigureAwait(false);
    if (!result.IsSuccess || result.Value is not { } offered)
    {
      _logger.LogWarning("Failed to read the tenant list from {ServerUri}.", serverUri);
      return null;
    }

    return offered.Select(x => new AssistTenantOption(x.TenantId, x.Name)).ToList();
  }

  private async Task GenerateNewCodeCoreAsync()
  {
    if (State is not AssistSessionState.Ready and not AssistSessionState.PendingConsent)
    {
      return;
    }

    ClearConsentPrompts();
    await EndCurrentSessionAsync().ConfigureAwait(false);
    await CreateSessionAsync(CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>
  /// The tenant saved for <paramref name="serverUri"/>, or null when the saved choice belongs to a
  /// different server. Settings hold one server and one tenant, so a saved id is only trustworthy
  /// beside the server it was saved with.
  /// </summary>
  private Guid? GetSavedTenantId(Uri serverUri)
  {
    var settings = _settingsService.GetSettings();
    return string.Equals(settings.ServerUrl, serverUri.ToString(), StringComparison.OrdinalIgnoreCase)
      ? settings.TenantId
      : null;
  }

  private async Task HandleConnectionLostCoreAsync()
  {
    if (State == AssistSessionState.Disconnected || _suppressConnectionLost)
    {
      return;
    }

    _logger.LogWarning("Assist hub connection lost. Reconnection was not possible.");
    await StopAllSessionHostsAsync().ConfigureAwait(false);
    _activeSessionId = null;
    Code = null;
    _connectedServerUri = null;
    ClearTenantChoice();
    ClearConsentPrompts();
    StatusMessage = Localization.StatusConnectionLost;
    SetState(AssistSessionState.Disconnected);
    RaiseStateChanged();
  }

  private Task HandleConsentCancelledCoreAsync(AssistConsentCancelledDto dto)
  {
    if (_activeSessionId != dto.SessionId)
    {
      return Task.CompletedTask;
    }

    _logger.LogInformation(
      "Viewer {ViewerId} cancelled their consent request for assist session {SessionId}.",
      dto.ViewerId,
      dto.SessionId);

    if (!TryRemoveConsentPrompt(dto.ViewerId, out var wasFront))
    {
      return Task.CompletedTask;
    }

    if (_consentPrompts.Count == 0)
    {
      StatusMessage = Localization.StatusConsentCancelled;
    }

    if (wasFront)
    {
      SettleStateAfterPromptRemoved();
      RaiseStateChanged();
    }

    return Task.CompletedTask;
  }

  private Task HandleConsentRequestedCoreAsync(AssistConsentRequestedDto dto)
  {
    if (_activeSessionId is not Guid activeSessionId || dto.SessionId != activeSessionId)
    {
      return Task.CompletedTask;
    }

    if (_consentPrompts.Any(x => x.ViewerId == dto.ViewerId))
    {
      // A reconnecting viewer re-asks for the same person. Two prompts would make the customer
      // approve the same join twice.
      _logger.LogInformation(
        "Ignoring a repeat consent request from viewer {ViewerId} of session {SessionId}.",
        dto.ViewerId,
        dto.SessionId);
      return Task.CompletedTask;
    }

    _consentPrompts.Add(new(dto.ViewerId, dto.ConsentNonce, dto.ViewerDisplayName, dto.ViewerEmail));
    PromoteFrontPrompt();
    StatusMessage = null;
    SetState(AssistSessionState.PendingConsent);
    return Task.CompletedTask;
  }

  private Task HandleConsentTimedOutCoreAsync(AssistConsentTimedOutDto dto)
  {
    if (_activeSessionId != dto.SessionId)
    {
      return Task.CompletedTask;
    }

    _logger.LogInformation(
      "The consent request from viewer {ViewerId} of assist session {SessionId} timed out.",
      dto.ViewerId,
      dto.SessionId);

    if (!TryRemoveConsentPrompt(dto.ViewerId, out var wasFront))
    {
      return Task.CompletedTask;
    }

    if (_consentPrompts.Count == 0)
    {
      StatusMessage = Localization.StatusConsentTimedOut;
    }

    if (wasFront)
    {
      SettleStateAfterPromptRemoved();
      RaiseStateChanged();
    }

    return Task.CompletedTask;
  }

  private async Task HandleReconnectedCoreAsync()
  {
    _logger.LogInformation("Assist hub reconnected. Generating a fresh code.");

    await EndCurrentSessionAsync().ConfigureAwait(false);
    await StopAllSessionHostsAsync().ConfigureAwait(false);
    ClearConsentPrompts();
    await CreateSessionCoreAsync(CancellationToken.None, Localization.StatusReconnected).ConfigureAwait(false);
    RaiseStateChanged();
  }

  private async Task HandleSessionEndedCoreAsync(AssistSessionEndedDto dto)
  {
    if (_activeSessionId is not Guid activeSessionId || dto.SessionId != activeSessionId)
    {
      return;
    }

    await StopAllSessionHostsAsync().ConfigureAwait(false);
    ClearConsentPrompts();
    await CreateSessionCoreAsync(CancellationToken.None, GetEndReasonMessage(dto.Reason)).ConfigureAwait(false);
    RaiseStateChanged();
  }

  private async Task HandleViewerEndedCoreAsync(AssistViewerEndedDto dto)
  {
    if (_activeSessionId != dto.SessionId)
    {
      return;
    }

    TryRemoveConsentPrompt(dto.ViewerId, out _);
    await StopSessionHostAsync(dto.ViewerId).ConfigureAwait(false);

    // The last viewer leaving acknowledges the removal instead of leaving "Connected to {name}." on
    // the idle screen. With others still up, their connected message stays.
    if (_sessionHosts.IsEmpty)
    {
      StatusMessage = GetEndReasonMessage(dto.Reason);
    }

    // Settles like every other prompt-removal path. A responder still running keeps the session
    // Active even when the retired viewer was the front prompt, so the modal does not strand over a
    // live session with no joiner behind it.
    SettleStateAfterPromptRemoved();
    RaiseStateChanged();
  }

  private async Task HandleSessionHostStoppedCoreAsync(Guid viewerId)
  {
    // Only that pairing ends. With other viewers still up the customer keeps the code and the
    // remaining sessions keep running, so the fresh-code path is reserved for the last one.
    if (_activeSessionId is null || !_sessionHosts.ContainsKey(viewerId))
    {
      return;
    }

    // The host stopped itself, so it is still registered here. Stopping it is what disposes the
    // container and the hosted services it owns.
    await StopSessionHostAsync(viewerId).ConfigureAwait(false);
    if (!_sessionHosts.IsEmpty || _consentPrompts.Count > 0)
    {
      SetState(_consentPrompts.Count > 0 ? AssistSessionState.PendingConsent : AssistSessionState.Active);
      RaiseStateChanged();
      return;
    }

    await EndCurrentSessionAsync().ConfigureAwait(false);
    ClearConsentPrompts();
    await CreateSessionCoreAsync(CancellationToken.None, Localization.StatusSessionEnded).ConfigureAwait(false);
    RaiseStateChanged();
  }

  private async Task HandleSessionStartedCoreAsync(AssistSessionStartedDto dto)
  {
    if (_activeSessionId is not Guid activeSessionId || dto.SessionId != activeSessionId)
    {
      return;
    }

    if (_connectedServerUri is not { } serverUri)
    {
      return;
    }

    if (_sessionHosts.ContainsKey(dto.ViewerId))
    {
      _logger.LogInformation(
        "Ignoring the start of viewer {ViewerId}; its responder is already running.",
        dto.ViewerId);
      return;
    }

    TryRemoveConsentPrompt(dto.ViewerId, out _);
    var name = string.IsNullOrWhiteSpace(dto.ViewerDisplayName) ?
      Localization.UnknownViewerLabelLower :
      dto.ViewerDisplayName;
    StatusMessage = string.Format(Localization.StatusConnectedToViewer, name);

    // A joiner still queued keeps the consent modal up. Dropping straight to Active would hide the
    // next prompt that TryRemoveConsentPrompt just promoted, leaving that joiner invisible until it
    // silently times out.
    SetState(_consentPrompts.Count > 0 ? AssistSessionState.PendingConsent : AssistSessionState.Active);
    RaiseStateChanged();

    await StartSessionHostAsync(
      dto.ViewerId,
      dto.ViewerEmail,
      new AssistSessionRequest(
        serverUri,
        dto.ViewerId,
        dto.AccessToken,
        dto.ViewerDisplayName)).ConfigureAwait(false);
  }

  private async Task<THubResult> InvokeHubAsync<THubResult>(
    Func<CancellationToken, Task<THubResult>> invoke,
    Func<THubResult> fallback)
  {
    // Bounded so a wedged server can never stall the work queue behind us. The hub interface has
    // no CancellationToken parameter, so the bound races our await rather than the wire call.
    using var cts = new CancellationTokenSource(_invokeTimeout);
    var invokeTask = invoke(cts.Token);
    var completed = await Task.WhenAny(invokeTask, Task.Delay(_invokeTimeout)).ConfigureAwait(false);
    return ReferenceEquals(completed, invokeTask)
      ? await invokeTask.ConfigureAwait(false)
      : fallback();
  }

  private void Post(Func<Task> work)
  {
    if (!_workQueue.Writer.TryWrite(work))
    {
      _logger.LogWarning("Dropped an assist work item after the controller was disposed.");
    }
  }

  private async Task ProcessQueueAsync()
  {
    await foreach (var work in _workQueue.Reader.ReadAllAsync().ConfigureAwait(false))
    {
      try
      {
        await work().ConfigureAwait(false);
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Unexpected error while processing an assist work item.");
        StatusMessage = Localization.StatusUnexpectedError;
        RaiseStateChanged();
      }
    }
  }

  private void RaiseStateChanged() => StateChanged?.Invoke();

  private async Task RespondToConsentCoreAsync(Guid viewerId, bool approved)
  {
    // One answer per viewer wins immediately; the modal for that viewer stays up until the start push
    // arrives. A different viewer's prompt is unaffected and stays answerable.
    if (_activeSessionId is not Guid sessionId || !_consentResponsesSent.Add(viewerId))
    {
      return;
    }

    if (_consentPrompts.FirstOrDefault(x => x.ViewerId == viewerId) is not { } prompt)
    {
      _consentResponsesSent.Remove(viewerId);
      return;
    }

    var result = await InvokeHubAsync(
      ct => _hubConnection.Server.RespondToAssistConsent(
        new(sessionId, viewerId, approved, prompt.ConsentNonce ?? Guid.Empty)),
      () => HubResult.Fail(Localization.StatusUnreachable));
    if (!result.IsSuccess)
    {
      _consentResponsesSent.Remove(viewerId);
      StatusMessage = result.Reason ?? Localization.StatusConsentResponseFailed;
      RaiseStateChanged();
      return;
    }

    if (approved)
    {
      // The prompt leaves the queue when AssistSessionStarted arrives, which is also when the
      // responder is built. Keeping it until then is what leaves the modal up over a live session.
      return;
    }

    TryRemoveConsentPrompt(viewerId, out _);
    SettleStateAfterPromptRemoved();
    RaiseStateChanged();
  }

  /// <summary>
  /// Drops every queued prompt and every in-flight answer. Used when the session they belong to stops
  /// existing.
  /// </summary>
  private void ClearConsentPrompts()
  {
    _consentPrompts.Clear();
    _consentResponsesSent.Clear();
    PromoteFrontPrompt();
  }

  /// <summary>
  /// Removes one queued prompt. Only the front entry is on screen, so whether the removed prompt was
  /// the front decides if the modal has to repaint.
  /// </summary>
  private bool TryRemoveConsentPrompt(Guid viewerId, out bool wasFront)
  {
    var index = _consentPrompts.FindIndex(x => x.ViewerId == viewerId);
    _consentResponsesSent.Remove(viewerId);
    if (index < 0)
    {
      wasFront = false;
      return false;
    }

    wasFront = index == 0;
    _consentPrompts.RemoveAt(index);
    if (wasFront)
    {
      PromoteFrontPrompt();
    }

    return true;
  }

  /// <summary>
  /// Points the prompt properties at whatever is now at the front of the queue, which may be nothing.
  /// </summary>
  private void PromoteFrontPrompt()
  {
    if (_consentPrompts.FirstOrDefault() is { } front)
    {
      PendingSessionId = _activeSessionId;
      PendingConsentViewerId = front.ViewerId;
      PendingConsentViewerName = front.ViewerName;
      PendingConsentEmail = front.ViewerEmail;
      PendingConsentNonce = front.ConsentNonce;
      return;
    }

    PendingSessionId = null;
    PendingConsentViewerId = null;
    PendingConsentViewerName = null;
    PendingConsentEmail = null;
    PendingConsentNonce = null;
  }

  /// <summary>
  /// Settles the session state once a prompt leaves the queue. Active while any responder is still
  /// up, Ready with the same code when nobody is connected, so the customer never loses a code just
  /// because one of several joiners left.
  /// </summary>
  private void SettleStateAfterPromptRemoved()
  {
    if (_consentPrompts.Count > 0 || State == AssistSessionState.Disconnected)
    {
      return;
    }

    SetState(_sessionHosts.IsEmpty ? AssistSessionState.Ready : AssistSessionState.Active);
  }

  private void SetState(AssistSessionState state, string? statusMessage = null)
  {
    // A null status means "keep the message the caller already set", so failure messages written
    // before transitioning to Disconnected are not wiped out.
    if (statusMessage is not null)
    {
      StatusMessage = statusMessage;
    }

    State = state;
    RaiseStateChanged();
  }

  private async Task StartSessionHostAsync(Guid viewerId, string? viewerEmail, AssistSessionRequest request)
  {
    try
    {
      var host = _sessionHostFactory.CreateSessionHost(request);
      var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

      _ = Task.Run(async () =>
      {
        var stopped = new TaskCompletionSource();
        using var registration = lifetime.ApplicationStopping.Register(stopped.SetResult);

        try
        {
          await stopped.Task.ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
          return;
        }

        // Skip the handoff when this side already tore the host down. That path finished
        // the session bookkeeping itself.
        if (!_sessionHosts.TryGetValue(viewerId, out var current) || !ReferenceEquals(current.Host, host))
        {
          return;
        }

        await EnqueueAsync(() => HandleSessionHostStoppedCoreAsync(viewerId)).ConfigureAwait(false);
      });

      // Publish the host before starting it. If the host faults during StartAsync, the stopped
      // watcher still recognizes it and tears the session down instead of stranding it active.
      _sessionHosts[viewerId] = new SessionResponder(host, request.ViewerDisplayName, viewerEmail);
      await host.StartAsync().ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to start the assist session host for viewer {ViewerId}.", viewerId);
      await StopSessionHostAsync(viewerId).ConfigureAwait(false);

      // One joiner's host failing must not take the other responders down or cost the customer the
      // code. The fresh-code path is reserved for when nothing is left, matching the host-stopped
      // path. The caller already removed this viewer's prompt before starting its host.
      if (!_sessionHosts.IsEmpty || _consentPrompts.Count > 0)
      {
        StatusMessage = Localization.StatusSessionStartFailed;
        SettleStateAfterPromptRemoved();
        RaiseStateChanged();
        return;
      }

      await EndCurrentSessionAsync().ConfigureAwait(false);
      ClearConsentPrompts();
      await CreateSessionCoreAsync(CancellationToken.None, Localization.StatusSessionStartFailed).ConfigureAwait(false);
      RaiseStateChanged();
    }
  }

  private async Task StopSessionHostAsync(Guid viewerId)
  {
    if (!_sessionHosts.TryRemove(viewerId, out var responder))
    {
      return;
    }

    var host = responder.Host;

    try
    {
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
      await host.StopAsync(cts.Token).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Error while stopping the assist session host for viewer {ViewerId}.", viewerId);
    }
    finally
    {
      host.Dispose();
    }
  }

  private async Task StopAllSessionHostsAsync()
  {
    foreach (var viewerId in _sessionHosts.Keys.ToList())
    {
      await StopSessionHostAsync(viewerId).ConfigureAwait(false);
    }
  }

  private async Task RemoveViewerCoreAsync(Guid viewerId)
  {
    if (_activeSessionId is not Guid sessionId)
    {
      return;
    }

    var result = await InvokeHubAsync(
      ct => _hubConnection.Server.RemoveAssistViewer(new(sessionId, viewerId)),
      () => HubResult.Fail(Localization.StatusUnreachable));
    if (!result.IsSuccess)
    {
      StatusMessage = result.Reason ?? Localization.StatusUnreachable;
      RaiseStateChanged();
      return;
    }

    // The server answers a removal with AssistViewerEnded, which is what actually tears the responder
    // down. Nothing to do here besides report a refusal.
  }

  /// <summary>
  /// The responder host running for one viewer, plus what to show the customer about them.
  /// </summary>
  private sealed record SessionResponder(IHost Host, string? ViewerName, string? Email);

  /// <summary>
  /// A viewer waiting on the customer's answer. The nonce is the one the server minted for this
  /// viewer at consent time and is what makes a stale answer fail instead of landing on someone else.
  /// </summary>
  private sealed record PendingConsentPrompt(
    Guid ViewerId,
    Guid? ConsentNonce,
    string? ViewerName,
    string? ViewerEmail);
}
