using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Assist;
using ControlR.Web.Server.Services.Authorization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Hubs;

/// <summary>
/// Control plane for ad-hoc remote control of unmanaged devices (issue 407). The assist app side
/// joins anonymously and is authorized by possession of the session id it created. The technician
/// side must additionally be a signed-in user holding the Flash Assist connect permission. Media
/// and input DTOs never pass through this hub. They ride the WebSocket relay, whose middleware
/// requires an authenticated requester.
/// </summary>
[AllowAnonymous]
public class AssistHub(
  UserManager<AppUser> userManager,
  IAssistSessionCache sessionCache,
  IAssistJoinAttemptTracker joinAttemptTracker,
  PartitionedRateLimiter<HubCallerContext> sessionCreateLimiter,
  IPermissionEvaluator permissionEvaluator,
  IResourceDescriptorFactory resourceFactory,
  ILogger<AssistHub> logger)
  : HubWithItems<IAssistHubClient>, IAssistHub
{
  /// <summary>
  /// A code is reusable now that several technicians join with one, so every rejection on the join
  /// path answers the same way. Telling a caller that a code exists but is full is what turns a
  /// nine digit code into an existence oracle.
  /// </summary>
  private const string JoinRejectedMessage = "The code is invalid or no longer active.";

  private const int MaxInvalidJoinAttempts = 10;

  private readonly IAssistJoinAttemptTracker _joinAttemptTracker = joinAttemptTracker;
  private readonly ILogger<AssistHub> _logger = logger;
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;
  private readonly IAssistSessionCache _sessionCache = sessionCache;
  private readonly PartitionedRateLimiter<HubCallerContext> _sessionCreateLimiter = sessionCreateLimiter;
  private readonly UserManager<AppUser> _userManager = userManager;

  public async Task<HubResult> CancelAssistConsent(CancelAssistConsentRequestDto request)
  {
    try
    {
      var tenantId = Context.User?.ToPrincipalDescriptor()?.TenantId;

      var session = await _sessionCache.TryGet(
        request.SessionId,
        tenantId,
        Context.ConnectionAborted);
      if (session is null)
      {
        return HubResult.Ok();
      }

      // Mirrors the guard in the respond path. A cancel from an app that predates ViewerId decodes to
      // Guid.Empty, which would otherwise match no viewer and read as a harmless no-op.
      if (request.ViewerId == Guid.Empty)
      {
        return HubResult.Fail("This assist app is out of date. Update it to answer consent requests.");
      }

      var viewer = session.Viewers.FirstOrDefault(x => x.ViewerId == request.ViewerId);
      if (viewer is null)
      {
        return HubResult.Ok();
      }

      if (Context.ConnectionId != viewer.ConnectionId)
      {
        return HubResult.Fail("Unauthorized.");
      }

      var returned = await _sessionCache.TryReturnViewerToWaiting(
        request.SessionId,
        tenantId,
        request.ViewerId,
        request.ConsentNonce,
        Context.ConnectionAborted);
      if (returned is null)
      {
        return HubResult.Ok();
      }

      _logger.LogInformation(
        "Viewer connection {ViewerConnectionId} cancelled the consent request for viewer {ViewerId} of assist session {SessionId}.",
        Context.ConnectionId,
        request.ViewerId,
        request.SessionId);

      await Clients
        .Client(session.AssistConnectionId)
        .AssistConsentCancelled(new(request.SessionId, request.ViewerId));

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while cancelling consent for assist session {SessionId}.", request.SessionId);
      return HubResult.Fail("An error occurred while cancelling the consent request.");
    }
  }

  public async Task<HubResult<CreateAssistSessionResponseDto>> CreateAssistSession()
  {
    try
    {
      // The cache bounds how many sessions exist in total. Without a per-host bound, one address
      // can create all of them and hold each waiting entry resident for the whole waiting window.
      using var lease = await _sessionCreateLimiter.AcquireAsync(
        Context,
        permitCount: 1,
        Context.ConnectionAborted);

      if (!lease.IsAcquired)
      {
        _logger.LogWarning(
          "Assist session creation rate limited for connection {ConnectionId}.",
          Context.ConnectionId);
        return HubResult.Fail<CreateAssistSessionResponseDto>(
          "Too many sessions have been started from this address recently. Wait a minute and try again.");
      }

      var session = await _sessionCache.Create(
        Context.ConnectionId,
        Context.ConnectionAborted);

      _logger.LogInformation(
        "Assist session {SessionId} created for connection {ConnectionId}.",
        session.SessionId,
        Context.ConnectionId);

      return HubResult.Ok(new CreateAssistSessionResponseDto(session.Code, session.SessionId));
    }
    catch (AssistSessionCapacityExceededException ex)
    {
      _logger.LogWarning("Assist session creation rejected: {Reason}", ex.Message);
      return HubResult.Fail<CreateAssistSessionResponseDto>(
        "The server is busy with too many assist sessions right now. Try again later.");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while creating an assist session.");
      return HubResult.Fail<CreateAssistSessionResponseDto>("An error occurred while creating the session.");
    }
  }

  public async Task<HubResult> EndAssistSession(EndAssistSessionRequestDto request)
  {
    try
    {
      var tenantId = Context.User?.ToPrincipalDescriptor()?.TenantId;

      var session = await _sessionCache.TryGet(
        request.SessionId,
        tenantId,
        Context.ConnectionAborted);
      if (session is null)
      {
        return HubResult.Ok();
      }

      // Ending is the anti-scam control, and it belongs to the customer. It has to get every
      // technician out in one action rather than only the one who triggered it, which is exactly why
      // a technician must not be able to call it: with several viewers connected, one technician's
      // exit would be everyone else's teardown. A technician leaves through RemoveAssistViewer on
      // their own viewer id. Removal also drops every per-viewer relay credential.
      if (Context.ConnectionId != session.AssistConnectionId)
      {
        return HubResult.Fail("Unauthorized.");
      }

      // Notify from the removed session, not the earlier fetch. A viewer that joined between the two
      // is in this list and would otherwise never learn the session ended, leaving its relay pair up.
      var removed = await _sessionCache.Remove(request.SessionId, Context.ConnectionAborted);
      if (removed is null)
      {
        return HubResult.Ok();
      }

      foreach (var viewer in removed.Viewers)
      {
        await Clients
          .Client(viewer.ConnectionId)
          .AssistSessionEnded(new(removed.SessionId, AssistSessionEndedReason.EndedByPeer));
      }

      await Clients
        .Client(removed.AssistConnectionId)
        .AssistSessionEnded(new(removed.SessionId, AssistSessionEndedReason.EndedByPeer));

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while ending assist session {SessionId}.", request.SessionId);
      return HubResult.Fail("An error occurred while ending the session.");
    }
  }

  public async Task<HubResult<JoinAssistSessionResponseDto>> JoinAssistSession(JoinAssistSessionRequestDto request)
  {
    try
    {
      if (Context.User?.TryGetUserId(out var userId) != true)
      {
        return HubResult.Fail<JoinAssistSessionResponseDto>("Unauthorized.");
      }

      // Resolved once for the whole method, so the code lookup and the consent transition can never
      // disagree about which tenant the technician is acting within.
      var tenantId = Context.User?.ToPrincipalDescriptor()?.TenantId;

      if (!await CanTechnicianConnect())
      {
        return HubResult.Fail<JoinAssistSessionResponseDto>(
          "You don't have permission to connect with Flash Assist. Ask an administrator for the Flash Assist permission.");
      }

      var attempts = _joinAttemptTracker.GetAttempts(userId);
      if (attempts >= MaxInvalidJoinAttempts)
      {
        _logger.LogWarning(
          "User {UserId} exceeded the invalid assist code limit.",
          userId);
        return HubResult.Fail<JoinAssistSessionResponseDto>(
          "Too many invalid codes were entered. Wait before trying again.");
      }

      var code = new string(request.Code.Where(char.IsDigit).ToArray());
      var session = code.Length == AssistSessionCache.CodeLength
        ? await _sessionCache.TryGetByCode(code, tenantId, Context.ConnectionAborted)
        : null;

      if (session is null)
      {
        _joinAttemptTracker.RecordInvalidAttempt(userId);
        return HubResult.Fail<JoinAssistSessionResponseDto>(JoinRejectedMessage);
      }

      var user = await _userManager.Users
        .AsNoTracking()
        .Include(x => x.UserPreferences)
        .FirstOrDefaultAsync(x => x.Id == userId, Context.ConnectionAborted);

      if (user is null)
      {
        _logger.LogError("User {UserId} not found while joining assist session.", userId);
        return HubResult.Fail<JoinAssistSessionResponseDto>("User not found.");
      }

      var displayName = GetDisplayName(user);

      var viewer = await _sessionCache.TryBeginConsent(
        session.SessionId,
        tenantId,
        Context.ConnectionId,
        userId,
        displayName,
        user.Email,
        Context.ConnectionAborted);

      // A refusal here means the code is live and simply will not take this caller, which is exactly
      // the distinction the message above refuses to draw. The attempt counter stays untouched,
      // because nothing about this answer says whether the code was ever real.
      if (viewer is null)
      {
        return HubResult.Fail<JoinAssistSessionResponseDto>(JoinRejectedMessage);
      }

      _logger.LogInformation(
        "User {DisplayName} ({UserId}, {Email}) requested assist session {SessionId} as viewer {ViewerId} from IP {RemoteIp}.",
        displayName,
        userId,
        user.Email,
        session.SessionId,
        viewer.ViewerId,
        Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString());

      await Clients
        .Client(session.AssistConnectionId)
        .AssistConsentRequested(new(
          session.SessionId,
          viewer.ViewerId,
          displayName,
          user.Email,
          viewer.ConsentNonce ?? Guid.Empty));

      return HubResult.Ok(new JoinAssistSessionResponseDto(
        session.SessionId,
        viewer.ViewerId,
        viewer.ConsentNonce ?? Guid.Empty));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while joining assist session.");
      return HubResult.Fail<JoinAssistSessionResponseDto>("An error occurred while joining the session.");
    }
  }

  public override async Task OnDisconnectedAsync(Exception? exception)
  {
    // ConnectionAborted is already canceled once disconnect handlers run, so cleanup gets its own
    // bounded token instead.
    using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var cleanupToken = cleanupCts.Token;

    // The caller dropping the connection is the same caller that joined the session, so their
    // tenant is the scope these transitions need. Null is the anonymous assist connection or a
    // server principal, both of which hold the session unscoped.
    var tenantId = Context.User?.ToPrincipalDescriptor()?.TenantId;

    try
    {
      var assistSessions = await _sessionCache.RemoveByAssistConnectionId(
        Context.ConnectionId,
        cleanupToken);

      // The customer leaving ends it for everyone, since nobody is left to approve or keep the
      // machine unlocked.
      foreach (var session in assistSessions)
      {
        foreach (var viewer in session.Viewers)
        {
          await Clients
            .Client(viewer.ConnectionId)
            .AssistSessionEnded(new(session.SessionId, AssistSessionEndedReason.PeerDisconnected));
        }
      }

      await RemoveViewerFromSessions(tenantId, cleanupToken);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while cleaning up assist sessions for connection {ConnectionId}.", Context.ConnectionId);
    }

    await base.OnDisconnectedAsync(exception);
  }

  public async Task<HubResult> RemoveAssistViewer(RemoveAssistViewerRequestDto request)
  {
    try
    {
      var tenantId = Context.User?.ToPrincipalDescriptor()?.TenantId;

      var session = await _sessionCache.TryGet(
        request.SessionId,
        tenantId,
        Context.ConnectionAborted);
      if (session is null)
      {
        return HubResult.Ok();
      }

      // Only the customer's connection may drop someone, plus one exception: a viewer may drop
      // themselves, which is no stronger than closing the tab since the disconnect handler does the
      // same thing. The row's own connection id is the proof, so a technician cannot name a peer's
      // viewer id and have it accepted.
      var target = session.Viewers.FirstOrDefault(x => x.ViewerId == request.ViewerId);
      if (target is null)
      {
        return HubResult.Ok();
      }

      var endedByPeer = Context.ConnectionId != target.ConnectionId;
      if (endedByPeer && Context.ConnectionId != session.AssistConnectionId)
      {
        return HubResult.Fail("Unauthorized.");
      }

      var removed = await _sessionCache.TryRemoveViewer(
        request.SessionId,
        tenantId,
        request.ViewerId,
        Context.ConnectionAborted);
      if (removed is null)
      {
        return HubResult.Ok();
      }

      _logger.LogInformation(
        "Assist session {SessionId} removed viewer {ViewerId} on connection {ViewerConnectionId}.",
        request.SessionId,
        removed.ViewerId,
        removed.ConnectionId);

      // The peer learns it is out the same way it would learn the whole session ended, so its own
      // relay requester and input handlers tear down rather than sit on a dead pair. Someone leaving
      // on their own already tore themselves down and is not waiting on this notice.
      if (endedByPeer)
      {
        await Clients
          .Client(removed.ConnectionId)
          .AssistSessionEnded(new(request.SessionId, AssistSessionEndedReason.EndedByPeer));
      }

      await Clients
        .Client(session.AssistConnectionId)
        .AssistViewerEnded(new(request.SessionId, removed.ViewerId, AssistSessionEndedReason.EndedByPeer));

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while removing viewer {ViewerId} from assist session {SessionId}.", request.ViewerId, request.SessionId);
      return HubResult.Fail("An error occurred while removing the viewer.");
    }
  }

  public async Task<HubResult> RespondToAssistConsent(RespondToAssistConsentRequestDto request)
  {
    try
    {
      // The customer answering the prompt is anonymous, so this resolves to null and the ownership
      // check below carries the call. A technician principal cannot drive this path into a session
      // outside its own tenant.
      var tenantId = Context.User?.ToPrincipalDescriptor()?.TenantId;

      var session = await _sessionCache.TryGet(
        request.SessionId,
        tenantId,
        Context.ConnectionAborted);
      if (session is null)
      {
        return HubResult.Fail("The session was not found.");
      }

      if (Context.ConnectionId != session.AssistConnectionId)
      {
        return HubResult.Fail("Unauthorized.");
      }

      // ViewerId is server-issued at join. An assist app that predates it sends no such key, which
      // MessagePack decodes as Guid.Empty. Reject that distinctly rather than as a stale prompt, so
      // the version skew is diagnosable instead of looking like a consent that timed out.
      if (request.ViewerId == Guid.Empty)
      {
        return HubResult.Fail("This assist app is out of date. Update it to answer consent requests.");
      }

      var viewer = session.Viewers.FirstOrDefault(x => x.ViewerId == request.ViewerId);
      if (viewer is null)
      {
        return HubResult.Fail("The consent request is no longer pending.");
      }

      if (!request.Approved)
      {
        var returned = await _sessionCache.TryReturnViewerToWaiting(
          request.SessionId,
          tenantId,
          request.ViewerId,
          request.ConsentNonce,
          Context.ConnectionAborted);

        if (returned is not null)
        {
          await Clients
            .Client(returned.ConnectionId)
            .AssistConsentResponded(new(
              request.SessionId,
              request.ViewerId,
              false,
              null,
              AssistConsentRespondedReason.Declined));

          await Clients
            .Client(session.AssistConnectionId)
            .AssistConsentCancelled(new(request.SessionId, request.ViewerId));
        }

        return HubResult.Ok();
      }

      // Both the viewer id and the nonce go to the cache, so an approval that was queued against one
      // peer cannot activate whichever peer happens to be pending now.
      var activated = await _sessionCache.TryActivate(
        request.SessionId,
        tenantId,
        request.ViewerId,
        request.ConsentNonce,
        Context.ConnectionAborted);
      if (activated is null)
      {
        return HubResult.Fail("The consent request is no longer pending.");
      }

      // The guessing budget refreshes only once the customer has actually let this technician in.
      // Resetting it when a code merely resolves would make one known-valid, reusable code a token
      // that re-arms the counter forever.
      if (Guid.TryParse(activated.UserId, out var viewerUserId))
      {
        _joinAttemptTracker.Reset(viewerUserId);
      }

      _logger.LogInformation(
        "Assist session {SessionId} accepted by the remote user for viewer {ViewerId} on connection {ViewerConnectionId}.",
        request.SessionId,
        activated.ViewerId,
        activated.ConnectionId);

      await Clients
        .Client(activated.ConnectionId)
        .AssistConsentResponded(new(
          request.SessionId,
          activated.ViewerId,
          true,
          activated.AccessToken));

      await Clients
        .Client(session.AssistConnectionId)
        .AssistSessionStarted(new(
          request.SessionId,
          activated.ViewerId,
          activated.AccessToken,
          activated.DisplayName,
          activated.Email));

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while responding to consent for assist session {SessionId}.", request.SessionId);
      return HubResult.Fail("An error occurred while responding to the consent request.");
    }
  }

  private static string GetDisplayName(AppUser user)
  {
    var displayName = user.UserPreferences
      ?.FirstOrDefault(x => x.Name == UserPreferenceNames.UserDisplayName)
      ?.Value;

    // An address is not a name to show the customer being served. ControlR stores the email as the
    // user name, so a login whose identity is an email reaches this method as one no matter which of
    // the two is picked. Empty means the assist app renders its own localized placeholder.
    return string.IsNullOrWhiteSpace(displayName) ? string.Empty : displayName;
  }

  /// <summary>
  /// Tenant-scoped capability check for the technician side of an assist session. A server
  /// principal has no tenant claim, so it is evaluated against the server resource. The
  /// permission itself only grants at tenant scope.
  /// </summary>
  private async Task<bool> CanTechnicianConnect()
  {
    if (Context.User?.ToPrincipalDescriptor() is not { } principal)
    {
      return false;
    }

    var resource = principal.TenantId is { } tenantId
      ? _resourceFactory.CreateTenant(tenantId)
      : _resourceFactory.CreateServer();

    var decision = await _permissionEvaluator.Evaluate(
      principal,
      PermissionNames.AssistSessionsConnect,
      resource,
      Context.ConnectionAborted);

    if (!decision.Allowed)
    {
      _logger.LogInformation(
        "User {UserId} denied {Permission} while joining assist session.",
        principal.PrincipalId,
        PermissionNames.AssistSessionsConnect);
    }

    return decision.Allowed;
  }

  /// <summary>
  /// Drops this connection's viewers, leaving each session itself alive for whoever remains. A
  /// technician dropping while still pending consent reads as a cancel, so the customer keeps the
  /// same code and simply stops seeing that prompt.
  /// </summary>
  private async Task RemoveViewerFromSessions(Guid? tenantId, CancellationToken cleanupToken)
  {
    // A connection can hold more than one session, because nothing stops a technician from joining a
    // second code while the first is still waiting on consent.
    var viewerSessions = (await _sessionCache.Snapshot(cleanupToken))
      .Where(session => session.Viewers.Any(viewer => viewer.ConnectionId == Context.ConnectionId))
      .ToList();

    foreach (var session in viewerSessions)
    {
      foreach (var viewer in session.Viewers.Where(viewer => viewer.ConnectionId == Context.ConnectionId).ToList())
      {
        var pending = viewer.Status == AssistViewerStatus.PendingConsent;
        var removed = pending
          ? await _sessionCache.TryReturnViewerToWaiting(
            session.SessionId,
            tenantId,
            viewer.ViewerId,
            viewer.ConsentNonce ?? Guid.Empty,
            cleanupToken)
          : await _sessionCache.TryRemoveViewer(
            session.SessionId,
            tenantId,
            viewer.ViewerId,
            cleanupToken);

        if (removed is null)
        {
          // The row may have been approved between the snapshot and here, so the pending-only removal
          // refused it. A connection that is gone must never leave an Active viewer behind, so fall
          // back to the removal that carries no status guard.
          removed = pending
            ? await _sessionCache.TryRemoveViewer(session.SessionId, tenantId, viewer.ViewerId, cleanupToken)
            : null;

          if (removed is null)
          {
            continue;
          }

          pending = false;
        }

        if (pending)
        {
          await Clients
            .Client(session.AssistConnectionId)
            .AssistConsentCancelled(new(session.SessionId, viewer.ViewerId));
          continue;
        }

        await Clients
          .Client(session.AssistConnectionId)
          .AssistViewerEnded(new(session.SessionId, viewer.ViewerId, AssistSessionEndedReason.PeerDisconnected));
      }
    }
  }
}
