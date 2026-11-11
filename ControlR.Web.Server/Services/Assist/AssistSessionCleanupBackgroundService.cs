using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Hosting;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.Assist;

/// <summary>
/// Ages out assist sessions that stalled: a consent prompt nobody answered, a code nobody used,
/// or a session that outlived any sane support call. Normal ends are disconnect-driven. This is
/// the safety net.
/// </summary>
public class AssistSessionCleanupBackgroundService(
  IAssistSessionCache sessionCache,
  IHubContext<AssistHub, IAssistHubClient> assistHub,
  TimeProvider timeProvider,
  ILogger<PeriodicBackgroundService> logger)
  : PeriodicBackgroundService(
    period: TimeSpan.FromSeconds(30),
    catchExceptions: true,
    timeProvider: timeProvider,
    logger: logger)
{
  private static readonly TimeSpan _activeExpiry = TimeSpan.FromHours(12);
  private static readonly TimeSpan _consentExpiry = TimeSpan.FromMinutes(1);
  private static readonly TimeSpan _waitingExpiry = TimeSpan.FromMinutes(30);

  private readonly IHubContext<AssistHub, IAssistHubClient> _assistHub = assistHub;
  private readonly IAssistSessionCache _sessionCache = sessionCache;
  private readonly TimeProvider _timeProvider = timeProvider;

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    var now = _timeProvider.GetUtcNow();
    var sessions = await _sessionCache.SnapshotAsync(stoppingToken);

    foreach (var session in sessions)
    {
      stoppingToken.ThrowIfCancellationRequested();

      await ExpireStaleConsentAsync(session, now, stoppingToken);
      await ExpireStaleSessionAsync(session, now, stoppingToken);
    }
  }

  /// <summary>
  /// Ages each unanswered consent on its own clock. A session that already has an approved viewer
  /// must not lose it because a later joiner never got an answer, and a joiner whose prompt nobody
  /// answered must not sit in the session until the session's own expiry.
  /// </summary>
  private async Task ExpireStaleConsentAsync(AssistSession session, DateTimeOffset now, CancellationToken stoppingToken)
  {
    foreach (var viewer in session.Viewers.Where(
               x => x.Status == AssistViewerStatus.PendingConsent &&
                 now - x.StatusChangedAt > _consentExpiry)
             .ToList())
    {
      // The worker ages sessions out of every tenant, so it passes no tenant scope.
      var returned = await _sessionCache.TryReturnViewerToWaitingAsync(
        session.SessionId,
        tenantId: null,
        viewer.ViewerId,
        viewer.ConsentNonce ?? Guid.Empty,
        stoppingToken);

      if (returned is null)
      {
        continue;
      }

      await _assistHub.Clients
        .Client(viewer.ConnectionId)
        .AssistConsentResponded(new(
          session.SessionId,
          viewer.ViewerId,
          false,
          null,
          AssistConsentRespondedReason.TimedOut));

      await _assistHub.Clients
        .Client(session.AssistConnectionId)
        .AssistConsentTimedOut(new(session.SessionId, viewer.ViewerId));
    }
  }

  private async Task ExpireStaleSessionAsync(AssistSession session, DateTimeOffset now, CancellationToken stoppingToken)
  {
    var age = now - session.StatusChangedAt;
    var expiry = session.Status == AssistSessionStatus.Active ? _activeExpiry : _waitingExpiry;
    if (age <= expiry)
    {
      return;
    }

    // Guards against removing a session that transitioned between the snapshot above and here.
    if (await _sessionCache.TryRemoveAsync(
          session.SessionId,
          session.Status,
          session.StatusChangedAt,
          stoppingToken) is null)
    {
      return;
    }

    // Tell the assist app its code expired instead of dropping it silently. The app mints a fresh
    // session on the notification so the customer is never left on a dead code.
    var reason = session.Status == AssistSessionStatus.Active
      ? AssistSessionEndedReason.SessionExpired
      : AssistSessionEndedReason.AccessCodeExpired;

    await NotifyEndedAsync(session, reason);
  }

  private async Task NotifyEndedAsync(AssistSession session, AssistSessionEndedReason reason)
  {
    foreach (var viewer in session.Viewers)
    {
      await _assistHub.Clients
        .Client(viewer.ConnectionId)
        .AssistSessionEnded(new(session.SessionId, reason));
    }

    await _assistHub.Clients
      .Client(session.AssistConnectionId)
      .AssistSessionEnded(new(session.SessionId, reason));
  }
}
