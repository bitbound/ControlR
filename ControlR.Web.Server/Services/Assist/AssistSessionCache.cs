using System.Security.Cryptography;
using ControlR.Libraries.Shared.Helpers;

namespace ControlR.Web.Server.Services.Assist;

public enum AssistSessionStatus
{
  WaitingForViewer,
  Active,
}

public enum AssistViewerStatus
{
  PendingConsent,
  Active,
}

/// <summary>
/// One technician inside a session. Several belong to a session at once, and each carries what is
/// per-peer rather than per-session: the relay access token, the consent nonce, and the status that
/// ages the consent prompt.
/// The <c>ViewerId</c> identifies this peer to the customer's app and to the relay. The relay pairs a
/// responder with a requester on an opaque <c>Guid</c> plus a role and knows nothing about assist, so
/// that id is what the pair is keyed by, and two viewers never share one. That is what keeps one
/// viewer's relay credentials from opening another viewer's stream. <c>AccessToken</c> is minted per
/// viewer at consent rather than per session at creation, so a peer the customer never approves never
/// holds usable relay credentials. Treat it as secret.
/// </summary>
public sealed record AssistViewer(
  Guid ViewerId,
  string ConnectionId,
  string UserId,
  string DisplayName,
  string? Email,
  string AccessToken,
  AssistViewerStatus Status,
  DateTimeOffset CreatedAt,
  DateTimeOffset StatusChangedAt,
  Guid? ConsentNonce);

/// <summary>
/// A customer's assist session. The code and the customer's own connection live here; everything
/// about a technician lives in the viewers.
/// <c>TenantId</c> is null until a technician joins, and the joining technician's own claim supplies
/// it. The customer's app is anonymous and never names a tenant. The binding is provisional while
/// nobody has been approved: a requester who is declined, cancels, or expires leaves the code free
/// for the technician the customer actually meant. <c>HasApprovedViewer</c> is what makes it
/// permanent, so a session the customer let someone into keeps its tenant after everyone leaves.
/// <c>Status</c> is derived from the viewers rather than stored alongside them: Active while any
/// viewer is Active, otherwise WaitingForViewer. It only moves when that boundary is crossed, which
/// is what keeps a technician who keeps rejoining a pending session from resetting the code's waiting
/// expiry onto the long session clock.
/// </summary>
public sealed record AssistSession(
  Guid SessionId,
  Guid? TenantId,
  string Code,
  string AssistConnectionId,
  AssistSessionStatus Status,
  DateTimeOffset CreatedAt,
  DateTimeOffset StatusChangedAt,
  IReadOnlyList<AssistViewer> Viewers,
  bool HasApprovedViewer = false);

/// <summary>
/// Thrown by <see cref="IAssistSessionCache.Create"/> when the global session cap is hit.
/// Session creation is anonymous, so the cap is the backpressure against memory exhaustion.
/// </summary>
public sealed class AssistSessionCapacityExceededException : Exception
{
  public AssistSessionCapacityExceededException()
    : base("The assist session capacity has been reached.")
  {
  }
}

/// <summary>
/// Store for ad-hoc assist sessions. Sessions are ephemeral by design. A server restart clears
/// them, which matches how one-time support codes behave on the products this mirrors. The async
/// surface is deliberate so a distributed implementation can swap in without touching callers.
/// <para>
/// The members below that take a <c>tenantId</c> filter on the stored session's tenant and return
/// null on a mismatch. A null there means the caller carries no tenant claim, so no tenant filter is
/// applied, and it is reserved for anonymous assist-side callers and server principals. A caller
/// whose principal does carry a tenant claim must pass that id, because null from one is how a
/// technician reaches another tenant's session. A session that no technician has joined yet carries
/// no tenant and matches any claim, which is what lets the first joiner reach it by code.
/// <see cref="TryBeginConsent"/> binds that tenant, and every later read is filtered by it. The
/// binding is released again if the session empties without an approval, so a declined or expired
/// request does not own the customer's code.
/// </para>
/// <para>
/// Every viewer mutation is addressed by <c>viewerId</c> and resolved through its tenant-scoped
/// session. Nothing reaches a viewer around its session, which is the property that stops one
/// viewer's consent nonce from activating a different viewer's stream.
/// </para>
/// </summary>
public interface IAssistSessionCache
{
  /// <summary>
  /// Creates a waiting session holding no viewers and no tenant. The first technician to join binds
  /// the tenant from their own claim. Codes stay unique across every session: the mint loop compares
  /// the candidate against every stored session, so a code never resolves to two of them.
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
  /// Activates one pending viewer. A null <c>tenantId</c> means no tenant filter is applied, which
  /// only an anonymous assist-side caller or a server principal may pass. The viewer id and the nonce
  /// must both match, so a stale approve for one peer cannot activate another.
  /// </summary>
  Task<AssistViewer?> TryActivate(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid consentNonce,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Adds a viewer to a session and puts it in front of the customer. The code is reusable, so this
  /// does not consume it, and a session that already holds viewers admits another. This is where a
  /// session takes its tenant: the first joiner's <c>tenantId</c> becomes the session's, and a later
  /// joiner from another tenant is refused. That binding is provisional until
  /// <see cref="TryActivate"/> approves someone, and an empty unapproved session releases it.
  /// Returns null when the session is gone, belongs to another tenant, already holds this user, or
  /// is at the per-session viewer cap.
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
  /// Gets a session by id. A null <c>tenantId</c> means no tenant filter is applied, which only an
  /// anonymous assist-side caller or a server principal may pass.
  /// </summary>
  Task<AssistSession?> TryGet(
    Guid sessionId,
    Guid? tenantId,
    CancellationToken cancellationToken = default);

  Task<AssistSession?> TryGetByAssistConnectionId(
    string assistConnectionId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Gets the session holding <paramref name="code"/>. A null <c>tenantId</c> means no tenant filter
  /// is applied, which only an anonymous assist-side caller or a server principal may pass.
  /// </summary>
  Task<AssistSession?> TryGetByCode(
    string code,
    Guid? tenantId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Gets the session holding a viewer on <paramref name="viewerConnectionId"/>, which is how
  /// disconnect cleanup finds what to drop when it knows the connection and nothing else.
  /// </summary>
  Task<AssistSession?> TryGetByViewerConnectionId(
    string viewerConnectionId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Removes the session only if it still matches the given status and status timestamp. Guards
  /// cleanup paths that decided from a stale snapshot against deleting a since-transitioned session.
  /// </summary>
  Task<AssistSession?> TryRemove(
    Guid sessionId,
    AssistSessionStatus expectedStatus,
    DateTimeOffset expectedStatusChangedAt,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Drops one viewer on the customer's authority, leaving the session and its code live for whoever
  /// remains. A null <c>tenantId</c> means no tenant filter is applied, which only an anonymous
  /// assist-side caller or a server principal may pass.
  /// </summary>
  Task<AssistViewer?> TryRemoveViewer(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Drops one viewer whose consent was declined or went unanswered. Requires the nonce, because the
  /// caller is answering one specific prompt. A null <c>tenantId</c> means no tenant filter is
  /// applied, which only an anonymous assist-side caller or a server principal may pass.
  /// </summary>
  Task<AssistViewer?> TryReturnViewerToWaiting(
    Guid sessionId,
    Guid? tenantId,
    Guid viewerId,
    Guid consentNonce,
    CancellationToken cancellationToken = default);
}

/// <summary>
/// <para>
/// In-memory <see cref="IAssistSessionCache"/>. The lock serializes state transitions within this
/// process only.
/// </para>
/// <para>
/// TODO: distributed store. This dictionary is per-process, so a second node sees none of these
/// sessions. Moving it to a shared store needs compare-and-set on each viewer's
/// <c>(Status, StatusChangedAt)</c> and on its <c>ConsentNonce</c>, which a plain distributed cache
/// cannot express, plus a key that carries the tenant. Sessions hold viewer PII and every viewer's
/// relay credentials, so the store must be treated as secret material.
/// </para>
/// </summary>
public sealed class AssistSessionCache(TimeProvider timeProvider, Func<string>? codeGenerator = null) : IAssistSessionCache
{
  public const int CodeLength = 9;
  public const int MaxTrackedSessions = 10_000;

  /// <summary>
  /// Bounds how many technicians one code admits. A code is handed out by the customer over the
  /// phone, so this is not a defense against a determined attacker. It is set for a support call that
  /// has gotten away from them, and it bounds what one anonymous code can make the server hold.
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
        // Uniqueness stays global, never per-tenant. Two sessions could otherwise hold the same
        // code, and the join lookup runs before a session has a tenant to filter on, so it would be
        // free to land on the wrong one.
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

        // The session only moves when this approval is what makes it Active. Approving a second
        // viewer onto an already-Active session leaves the timestamp alone, so the sweep's cap on a
        // running session still counts from the first activation rather than the last.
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

      // One row per technician per session. Without this, a second tab leaves the customer looking at
      // two entries for the same person, each with its own input authority over one machine.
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
      if (!_sessions.TryGetValue(sessionId, out var session) ||
          session.Status != expectedStatus ||
          session.StatusChangedAt != expectedStatusChangedAt)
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
      // The session resolves under the tenant filter first, so a viewer is never reachable around its
      // tenant, and the nonce is compared under the same lock that writes the result.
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

    // An empty session nobody was ever approved into gives its tenant back. Otherwise the first
    // requester owns the code for good, and a customer who read it to the wrong organization, or
    // whose prompt expired, could never reach the technician they meant without minting a new code.
    var releasedTenantId = remaining.Count == 0 && !session.HasApprovedViewer
      ? null
      : session.TenantId;

    // Losing the last active viewer puts the code back in front of the customer as waiting, and the
    // waiting clock starts here rather than at the original mint.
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
