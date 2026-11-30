using System.Security.Cryptography;
using ControlR.Libraries.Shared.Helpers;

namespace ControlR.Web.Server.Services.Assist;

/// <summary>
/// Store for ad-hoc assist sessions. Sessions are ephemeral, so a server restart clears them. Members
/// taking a <c>tenantId</c> return null on a tenant mismatch, and a null filter is reserved for
/// anonymous assist-side callers and server principals.
/// </summary>
public interface IAssistSessionCache
{
  /// <summary>
  /// Creates a waiting session holding no viewers and no tenant.
  /// </summary>
  Task<AssistSession> Create(
    string assistConnectionId,
    CancellationToken cancellationToken = default);

  Task<AssistSession?> Remove(Guid sessionId, CancellationToken cancellationToken = default);

  Task<IReadOnlyList<AssistSession>> RemoveByAssistConnectionId(
    string assistConnectionId,
    CancellationToken cancellationToken = default);

  Task<IReadOnlyList<AssistSession>> Snapshot(CancellationToken cancellationToken = default);

  /// <summary>
  /// Activates one pending viewer. The viewer id and nonce must both match, so a stale approve
  /// cannot activate another viewer.
  /// </summary>
  Task<AssistViewer?> TryActivate(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid consentNonce,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Adds a viewer awaiting the customer's consent. The code is not consumed. The first joiner's
  /// <c>tenantId</c> becomes the session's, and a later joiner from another tenant is refused.
  /// Returns null when the session is gone, belongs to another tenant, already holds this user, or
  /// is at the viewer cap.
  /// </summary>
  Task<AssistViewer?> TryBeginConsent(
    Guid sessionId,
    Guid? tenantId,
    string viewerConnectionId,
    Guid viewerUserId,
    string displayName,
    string? email,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Gets a session by id.
  /// </summary>
  Task<AssistSession?> TryGet(
    Guid sessionId,
    Guid? tenantId,
    CancellationToken cancellationToken = default);

  Task<AssistSession?> TryGetByAssistConnectionId(
    string assistConnectionId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Gets the session holding <paramref name="code"/>.
  /// </summary>
  Task<AssistSession?> TryGetByCode(
    string code,
    Guid? tenantId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Gets the session holding a viewer on <paramref name="viewerConnectionId"/>.
  /// </summary>
  Task<AssistSession?> TryGetByViewerConnectionId(
    string viewerConnectionId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Removes the session only if it still matches the given status and status change time and holds
  /// no viewers.
  /// </summary>
  Task<AssistSession?> TryRemove(
    Guid sessionId,
    AssistSessionStatus expectedStatus,
    DateTimeOffset expectedStatusChangedAt,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Drops one viewer, leaving the session and its code live for whoever remains.
  /// </summary>
  Task<AssistViewer?> TryRemoveViewer(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Drops one viewer whose consent was declined or went unanswered. The nonce must match, since the
  /// caller is answering one specific prompt.
  /// </summary>
  Task<AssistViewer?> TryReturnViewerToWaiting(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid consentNonce,
    CancellationToken cancellationToken = default);
}

/// <summary>
/// In-memory <see cref="IAssistSessionCache"/>. The lock only serializes within this process.
/// Sessions hold viewer PII and relay credentials, so a shared store would have to treat them as
/// secret.
/// </summary>
public sealed class AssistSessionCache(TimeProvider timeProvider, Func<string>? codeGenerator = null) : IAssistSessionCache
{
  public const int CodeLength = 9;
  public const int MaxTrackedSessions = 10_000;

  /// <summary>
  /// Bounds how many technicians one code admits. A code is handed out by the customer, so this
  /// limits what one anonymous code can make the server hold rather than stopping a determined
  /// attacker.
  /// </summary>
  public const int MaxViewersPerSession = 8;

  private const string DigitPool = "0123456789";

  private readonly Func<string> _codeGenerator = codeGenerator ?? GenerateCode;
  private readonly Dictionary<Guid, AssistSession> _sessions = [];
  private readonly object _sync = new();
  private readonly TimeProvider _timeProvider = timeProvider;

  public Task<AssistSession> Create(
    string assistConnectionId,
    CancellationToken cancellationToken = default)
  {
    Guard.IsNotNullOrWhiteSpace(assistConnectionId);
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      var stale = _sessions.Values
        .Where(x => x.AssistConnectionId == assistConnectionId)
        .Select(x => x.SessionId)
        .ToList();

      foreach (var sessionId in stale)
      {
        _sessions.Remove(sessionId);
      }

      if (_sessions.Count >= MaxTrackedSessions)
      {
        throw new AssistSessionCapacityExceededException();
      }

      var now = _timeProvider.GetUtcNow();
      string code;
      do
      {
        // Uniqueness stays global. The join lookup runs before a session has a tenant, so a shared
        // code could land on the wrong session.
        code = _codeGenerator();
      }
      while (_sessions.Values.Any(x => x.Code == code));

      var session = new AssistSession(
        Guid.NewGuid(),
        null,
        code,
        assistConnectionId,
        AssistSessionStatus.WaitingForViewer,
        now,
        now,
        []);

      _sessions.Add(session.SessionId, session);
      return Task.FromResult(session);
    }
  }

  public Task<AssistSession?> Remove(Guid sessionId, CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      return Task.FromResult(_sessions.Remove(sessionId, out var session) ? session : null);
    }
  }

  public Task<IReadOnlyList<AssistSession>> RemoveByAssistConnectionId(
    string assistConnectionId,
    CancellationToken cancellationToken = default)
  {
    return RemoveWhere(x => x.AssistConnectionId == assistConnectionId, cancellationToken);
  }

  public Task<IReadOnlyList<AssistSession>> Snapshot(CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      return Task.FromResult<IReadOnlyList<AssistSession>>(_sessions.Values.ToList());
    }
  }

  public Task<AssistViewer?> TryActivate(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid consentNonce,
    CancellationToken cancellationToken = default)
  {
    return MutateViewer(
      sessionId,
      tenantId,
      viewerId,
      expectedConsentNonce: consentNonce,
      canMutate: viewer => viewer.Status == AssistViewerStatus.PendingConsent,
      mutate: (session, viewer) =>
      {
        var activated = viewer with
        {
          Status = AssistViewerStatus.Active,
          StatusChangedAt = _timeProvider.GetUtcNow(),
          ConsentNonce = null
        };

        // Only the first approval moves the session timestamp, so the expiry cap counts from the
        // first activation rather than the last.
        var nextSession = session.Status == AssistSessionStatus.Active
          ? session with { Viewers = ReplaceViewer(session.Viewers, activated), HasApprovedViewer = true }
          : session with
          {
            Viewers = ReplaceViewer(session.Viewers, activated),
            Status = AssistSessionStatus.Active,
            StatusChangedAt = activated.StatusChangedAt,
            HasApprovedViewer = true
          };

        return (nextSession, activated);
      },
      cancellationToken);
  }

  public Task<AssistViewer?> TryBeginConsent(
    Guid sessionId,
    Guid? tenantId,
    string viewerConnectionId,
    Guid viewerUserId,
    string displayName,
    string? email,
    CancellationToken cancellationToken = default)
  {
    Guard.IsNotNullOrWhiteSpace(viewerConnectionId);
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      if (!_sessions.TryGetValue(sessionId, out var session) || !MatchesTenant(session, tenantId))
      {
        return Task.FromResult<AssistViewer?>(null);
      }

      // One row per technician. A second tab would otherwise show the customer two entries for the
      // same person.
      if (session.Viewers.Any(x => x.UserId == viewerUserId.ToString()) ||
          session.Viewers.Count >= MaxViewersPerSession)
      {
        return Task.FromResult<AssistViewer?>(null);
      }

      var now = _timeProvider.GetUtcNow();
      var viewer = new AssistViewer(
        Guid.NewGuid(),
        viewerConnectionId,
        viewerUserId.ToString(),
        displayName,
        email,
        RandomGenerator.CreateAccessToken(),
        AssistViewerStatus.PendingConsent,
        now,
        now,
        Guid.NewGuid());

      // The first technician to ask owns the session's tenant. Binding here rather than at create is
      // what keeps an anonymous caller from naming the tenant a session belongs to.
      _sessions[sessionId] = session with
      {
        TenantId = session.TenantId ?? tenantId,
        Viewers = [.. session.Viewers, viewer]
      };
      return Task.FromResult<AssistViewer?>(viewer);
    }
  }

  public Task<AssistSession?> TryGet(
    Guid sessionId,
    Guid? tenantId,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      return Task.FromResult<AssistSession?>(
        _sessions.TryGetValue(sessionId, out var session) && MatchesTenant(session, tenantId)
          ? session
          : null);
    }
  }

  public Task<AssistSession?> TryGetByAssistConnectionId(
    string assistConnectionId,
    CancellationToken cancellationToken = default)
  {
    return TryGetFirst(x => x.AssistConnectionId == assistConnectionId, cancellationToken);
  }

  public Task<AssistSession?> TryGetByCode(
    string code,
    Guid? tenantId,
    CancellationToken cancellationToken = default)
  {
    return TryGetFirst(x => x.Code == code && MatchesTenant(x, tenantId), cancellationToken);
  }

  public Task<AssistSession?> TryGetByViewerConnectionId(
    string viewerConnectionId,
    CancellationToken cancellationToken = default)
  {
    return TryGetFirst(
      x => x.Viewers.Any(viewer => viewer.ConnectionId == viewerConnectionId),
      cancellationToken);
  }

  public Task<AssistSession?> TryRemove(
    Guid sessionId,
    AssistSessionStatus expectedStatus,
    DateTimeOffset expectedStatusChangedAt,
    CancellationToken cancellationToken = default)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      // A joiner can arrive after the caller's read without changing status or timestamp, so the
      // empty-viewer requirement is enforced here under the same lock.
      if (!_sessions.TryGetValue(sessionId, out var session) ||
          session.Status != expectedStatus ||
          session.StatusChangedAt != expectedStatusChangedAt ||
          session.Viewers.Count > 0)
      {
        return Task.FromResult<AssistSession?>(null);
      }

      _sessions.Remove(sessionId);
      return Task.FromResult<AssistSession?>(session);
    }
  }

  public Task<AssistViewer?> TryRemoveViewer(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    CancellationToken cancellationToken = default)
  {
    return MutateViewer(
      sessionId,
      tenantId,
      viewerId,
      expectedConsentNonce: null,
      canMutate: _ => true,
      mutate: (session, viewer) => (RemoveViewer(session, viewer.ViewerId), viewer),
      cancellationToken);
  }

  public Task<AssistViewer?> TryReturnViewerToWaiting(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid consentNonce,
    CancellationToken cancellationToken = default)
  {
    return MutateViewer(
      sessionId,
      tenantId,
      viewerId,
      expectedConsentNonce: consentNonce,
      canMutate: viewer => viewer.Status == AssistViewerStatus.PendingConsent,
      mutate: (session, viewer) => (RemoveViewer(session, viewer.ViewerId), viewer),
      cancellationToken);
  }

  private static string GenerateCode()
  {
    var chars = new char[CodeLength];
    for (var i = 0; i < CodeLength; i++)
    {
      chars[i] = DigitPool[RandomNumberGenerator.GetInt32(DigitPool.Length)];
    }

    return new string(chars);
  }

  private static bool MatchesTenant(AssistSession session, Guid? tenantId) =>
    tenantId is null || session.TenantId is null || session.TenantId == tenantId;

  private static IReadOnlyList<AssistViewer> ReplaceViewer(
    IReadOnlyList<AssistViewer> viewers,
    AssistViewer viewer)
  {
    var updated = viewers.ToList();
    var index = updated.FindIndex(x => x.ViewerId == viewer.ViewerId);
    if (index < 0)
    {
      updated.Add(viewer);
    }
    else
    {
      updated[index] = viewer;
    }

    return updated;
  }

  private Task<AssistViewer?> MutateViewer(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid? expectedConsentNonce,
    Func<AssistViewer, bool> canMutate,
    Func<AssistSession, AssistViewer, (AssistSession Session, AssistViewer Viewer)> mutate,
    CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      // The tenant filter runs first, and the nonce is compared under the lock that writes the result.
      if (!_sessions.TryGetValue(sessionId, out var session) || !MatchesTenant(session, tenantId))
      {
        return Task.FromResult<AssistViewer?>(null);
      }

      var viewer = session.Viewers.FirstOrDefault(x => x.ViewerId == viewerId);
      if (viewer is null ||
          !canMutate(viewer) ||
          (expectedConsentNonce is { } nonce && viewer.ConsentNonce != nonce))
      {
        return Task.FromResult<AssistViewer?>(null);
      }

      var (nextSession, nextViewer) = mutate(session, viewer);
      _sessions[sessionId] = nextSession;
      return Task.FromResult<AssistViewer?>(nextViewer);
    }
  }

  private AssistSession RemoveViewer(AssistSession session, Guid viewerId)
  {
    var remaining = session.Viewers.Where(x => x.ViewerId != viewerId).ToList();
    var stillActive = remaining.Any(x => x.Status == AssistViewerStatus.Active);

    // An empty session nobody was approved into gives its tenant back, so a customer who read the
    // code to the wrong organization can still reach the right technician.
    var releasedTenantId = remaining.Count == 0 && !session.HasApprovedViewer
      ? null
      : session.TenantId;

    // Losing the last active viewer puts the code back in front of the customer as waiting, with a
    // fresh clock.
    return session.Status != AssistSessionStatus.Active || stillActive
      ? session with { Viewers = remaining, TenantId = releasedTenantId }
      : session with
      {
        Viewers = remaining,
        TenantId = releasedTenantId,
        Status = AssistSessionStatus.WaitingForViewer,
        StatusChangedAt = _timeProvider.GetUtcNow()
      };
  }

  private Task<IReadOnlyList<AssistSession>> RemoveWhere(
    Func<AssistSession, bool> predicate,
    CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      var removed = _sessions.Values.Where(predicate).ToList();
      foreach (var session in removed)
      {
        _sessions.Remove(session.SessionId);
      }

      return Task.FromResult<IReadOnlyList<AssistSession>>(removed);
    }
  }

  private Task<AssistSession?> TryGetFirst(Func<AssistSession, bool> predicate, CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();

    lock (_sync)
    {
      return Task.FromResult(_sessions.Values.FirstOrDefault(predicate));
    }
  }
}
