using ControlR.Web.Server.Services.Assist;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.Web.Server.Tests;

public class AssistSessionCacheTests
{
  private readonly AssistSessionCache _cache;
  private readonly Guid _tenantId = Guid.NewGuid();
  private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

  public AssistSessionCacheTests()
  {
    _cache = new AssistSessionCache(_timeProvider);
  }

  [Fact]
  public async Task Create_CalledTwiceForSameConnection_ReplacesPreviousSession()
  {
    var ct = TestContext.Current.CancellationToken;
    var first = await _cache.Create("assist-conn-1", ct);
    var second = await _cache.Create("assist-conn-1", ct);

    Assert.NotEqual(first.SessionId, second.SessionId);
    Assert.Null(await _cache.TryGet(first.SessionId, _tenantId, ct));
    Assert.NotNull(await _cache.TryGet(second.SessionId, _tenantId, ct));
    Assert.NotNull(await _cache.TryGetByCode(second.Code, _tenantId, ct));
    var byConnection = await _cache.TryGetByAssistConnectionId("assist-conn-1", ct);
    Assert.Equal(second.SessionId, byConnection?.SessionId);
  }

  [Fact]
  public async Task Create_NewSession_ReturnsDigitCodeAndWaitingStatusWithNoTenant()
  {
    var session = await _cache.Create("assist-conn-1", TestContext.Current.CancellationToken);

    Assert.Equal(AssistSessionStatus.WaitingForViewer, session.Status);
    Assert.Equal(AssistSessionCache.CodeLength, session.Code.Length);
    Assert.True(session.Code.All(char.IsDigit));
    Assert.Empty(session.Viewers);

    // The anonymous caller never names a tenant, so the session carries none until a technician
    // joins. A create that took one would put the choice back in the unauthenticated app's hands.
    Assert.Null(session.TenantId);
  }

  [Fact]
  public async Task Create_WhenGeneratedCodeCollides_RegeneratesUntilUnique()
  {
    var attempts = 0;
    string NextCode() => ++attempts <= 2 ? "111111111" : "222222222";
    var cache = new AssistSessionCache(_timeProvider, NextCode);
    var ct = TestContext.Current.CancellationToken;

    var first = await cache.Create("assist-conn-1", ct);
    var second = await cache.Create("assist-conn-2", ct);

    Assert.Equal("111111111", first.Code);
    Assert.Equal("222222222", second.Code);
  }

  [Fact]
  public async Task Create_WhenGlobalCapacityReached_ThrowsCapacityException()
  {
    var ct = TestContext.Current.CancellationToken;
    for (var i = 0; i < AssistSessionCache.MaxTrackedSessions; i++)
    {
      _ = await _cache.Create($"assist-conn-{i}", ct);
    }

    await Assert.ThrowsAsync<AssistSessionCapacityExceededException>(
      () => _cache.Create("assist-conn-overflow", ct));
  }

  [Fact]
  public async Task RemoveByAssistConnectionId_WithMultipleSessions_RemovesOnlyMatchingSessions()
  {
    var ct = TestContext.Current.CancellationToken;
    var mine = await _cache.Create("assist-conn-1", ct);
    var other = await _cache.Create("assist-conn-2", ct);

    var removed = await _cache.RemoveByAssistConnectionId("assist-conn-1", ct);

    Assert.Single(removed);
    Assert.Equal(mine.SessionId, removed[0].SessionId);
    Assert.NotNull(await _cache.TryGet(other.SessionId, _tenantId, ct));
  }

  [Fact]
  public async Task Snapshot_ReturnsAllSessions()
  {
    var ct = TestContext.Current.CancellationToken;
    _ = await _cache.Create("assist-conn-1", ct);
    _ = await _cache.Create("assist-conn-2", ct);

    var snapshot = await _cache.Snapshot(ct);

    Assert.Equal(2, snapshot.Count);
  }

  /// <summary>
  /// Pins that the session clock counts from the first activation. A second approval would otherwise
  /// keep pushing the cap on a running session forward for as long as technicians keep joining.
  /// </summary>
  [Fact]
  public async Task TryActivate_SecondViewer_LeavesTheSessionClockAtTheFirstActivation()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var first = await BeginConsent(session.SessionId, "viewer-conn-1");
    _ = await _cache.TryActivate(session.SessionId, _tenantId, first.ViewerId, first.ConsentNonce!.Value, ct);
    var afterFirst = await _cache.TryGet(session.SessionId, _tenantId, ct);
    var second = await BeginConsent(session.SessionId, "viewer-conn-2", userId: Guid.NewGuid());

    _timeProvider.Advance(TimeSpan.FromMinutes(10));
    _ = await _cache.TryActivate(session.SessionId, _tenantId, second.ViewerId, second.ConsentNonce!.Value, ct);

    var afterSecond = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.Equal(AssistSessionStatus.Active, afterSecond?.Status);
    Assert.Equal(afterFirst?.StatusChangedAt, afterSecond?.StatusChangedAt);
  }

  [Fact]
  public async Task TryActivate_TransitionsAdvanceTimestampFromTimeProvider()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    _timeProvider.Advance(TimeSpan.FromMinutes(5));
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");

    _timeProvider.Advance(TimeSpan.FromMinutes(3));
    var active = await _cache.TryActivate(
      session.SessionId,
      _tenantId,
      pending.ViewerId,
      pending.ConsentNonce!.Value,
      ct);

    Assert.Equal(_timeProvider.GetUtcNow(), active?.StatusChangedAt);
    Assert.True(active?.StatusChangedAt > pending.StatusChangedAt);
  }

  [Fact]
  public async Task TryActivate_WhenPendingConsent_TransitionsViewerAndSessionToActive()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");

    var active = await _cache.TryActivate(
      session.SessionId,
      _tenantId,
      pending.ViewerId,
      pending.ConsentNonce!.Value,
      ct);

    Assert.NotNull(active);
    Assert.Equal(AssistViewerStatus.Active, active.Status);
    Assert.Null(active.ConsentNonce);
    Assert.Equal(AssistSessionStatus.Active, (await _cache.TryGet(session.SessionId, _tenantId, ct))?.Status);
  }

  [Fact]
  public async Task TryActivate_WithAnotherTenantId_ReturnsNullAndKeepsTheViewer()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");

    var activated = await _cache.TryActivate(
      session.SessionId,
      Guid.NewGuid(),
      pending.ViewerId,
      pending.ConsentNonce!.Value,
      ct);

    Assert.Null(activated);
    Assert.Equal(
      AssistViewerStatus.PendingConsent,
      (await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers.Single().Status);
  }

  /// <summary>
  /// Pins the cross-viewer guard. Each viewer carries its own nonce, so approving must match both the
  /// viewer and that viewer's nonce. Matching either one alone would let one technician's approval
  /// hand another technician's relay credentials to whoever asked.
  /// </summary>
  [Fact]
  public async Task TryActivate_WithAnotherViewersNonce_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var first = await BeginConsent(session.SessionId, "viewer-conn-1");
    var second = await BeginConsent(session.SessionId, "viewer-conn-2", userId: Guid.NewGuid());

    Assert.Null(await _cache.TryActivate(session.SessionId, _tenantId, first.ViewerId, second.ConsentNonce!.Value, ct));
    Assert.Null(await _cache.TryActivate(session.SessionId, _tenantId, second.ViewerId, first.ConsentNonce!.Value, ct));
    Assert.Equal(
      AssistViewerStatus.PendingConsent,
      (await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers.Single(x => x.ViewerId == first.ViewerId).Status);
  }

  [Fact]
  public async Task TryActivate_WithNoViewers_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);

    Assert.Null(await _cache.TryActivate(session.SessionId, _tenantId, Guid.NewGuid(), Guid.NewGuid(), ct));
  }

  [Fact]
  public async Task TryActivate_WithStaleConsentNonce_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");

    Assert.Null(await _cache.TryActivate(session.SessionId, _tenantId, pending.ViewerId, Guid.NewGuid(), ct));
    Assert.Equal(
      AssistViewerStatus.PendingConsent,
      (await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers.Single().Status);
  }

  [Fact]
  public async Task TryBeginConsent_AfterRePromptMints_TheRetiredNonceCannotActivate()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var first = await BeginConsent(session.SessionId, "viewer-conn-1", "First");
    _ = await _cache.TryReturnViewerToWaiting(
      session.SessionId,
      _tenantId,
      first.ViewerId,
      first.ConsentNonce!.Value,
      ct);

    var second = await BeginConsent(session.SessionId, "viewer-conn-2", "Second");

    Assert.NotNull(second);
    Assert.NotEqual(first.ConsentNonce, second.ConsentNonce);
    Assert.Null(await _cache.TryActivate(session.SessionId, _tenantId, first.ViewerId, first.ConsentNonce!.Value, ct));
    Assert.NotNull(await _cache.TryActivate(session.SessionId, _tenantId, second.ViewerId, second.ConsentNonce!.Value, ct));
  }

  /// <summary>
  /// Pins where a session takes its tenant. The first technician to ask supplies it from their own
  /// claim, and a later joiner from another tenant is refused rather than sharing the session.
  /// </summary>
  [Fact]
  public async Task TryBeginConsent_FirstJoiner_BindsTheSessionToTheirTenant()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);

    // Before anyone joins, any tenant's code lookup reaches the session, which is what lets the
    // first technician find it at all.
    Assert.NotNull(await _cache.TryGetByCode(session.Code, Guid.NewGuid(), ct));

    _ = await BeginConsent(session.SessionId, "viewer-conn-1");

    Assert.Equal(_tenantId, (await _cache.TryGet(session.SessionId, _tenantId, ct))?.TenantId);
  }

  /// <summary>
  /// Pins the per-person dedupe. A second tab from the same account would otherwise give the customer
  /// two rows for one technician, each with its own input authority over the same machine.
  /// </summary>
  [Fact]
  public async Task TryBeginConsent_SameUserAlreadyHeld_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var userId = Guid.NewGuid();
    _ = await BeginConsent(session.SessionId, "viewer-conn-1", "First", userId);

    var duplicate = await _cache.TryBeginConsent(
      session.SessionId,
      _tenantId,
      "viewer-conn-2",
      userId,
      "First again",
      null,
      ct);

    Assert.Null(duplicate);
    Assert.Single((await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers ?? []);
  }

  [Fact]
  public async Task TryBeginConsent_TwoViewers_GetDistinctRelayCredentials()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);

    var first = await BeginConsent(session.SessionId, "viewer-conn-1");
    var second = await BeginConsent(session.SessionId, "viewer-conn-2");

    // The relay pairs peers on an id plus a token and knows nothing about assist, so sharing either
    // one would let a viewer open someone else's stream.
    Assert.NotEqual(first.ViewerId, second.ViewerId);
    Assert.NotEqual(first.AccessToken, second.AccessToken);
  }

  [Fact]
  public async Task TryBeginConsent_WhenViewerCapReached_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    for (var i = 0; i < AssistSessionCache.MaxViewersPerSession; i++)
    {
      _ = await BeginConsent(session.SessionId, $"viewer-conn-{i}");
    }

    var overflow = await _cache.TryBeginConsent(
      session.SessionId,
      _tenantId,
      "viewer-conn-overflow",
      Guid.NewGuid(),
      "Raj",
      null,
      ct);

    Assert.Null(overflow);
    Assert.Equal(AssistSessionCache.MaxViewersPerSession, (await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers.Count);
  }

  [Fact]
  public async Task TryBeginConsent_WhenWaitingForViewer_StoresViewerPendingWithItsOwnCredentials()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var viewerUserId = Guid.NewGuid();

    var pending = await _cache.TryBeginConsent(
      session.SessionId,
      _tenantId,
      "viewer-conn-1",
      viewerUserId,
      "Jane Tech",
      "jane@example.com",
      ct);

    Assert.NotNull(pending);
    Assert.Equal(AssistViewerStatus.PendingConsent, pending.Status);
    Assert.Equal("viewer-conn-1", pending.ConnectionId);
    Assert.Equal(viewerUserId.ToString(), pending.UserId);
    Assert.Equal("Jane Tech", pending.DisplayName);
    Assert.Equal("jane@example.com", pending.Email);
    Assert.False(string.IsNullOrWhiteSpace(pending.AccessToken));
    Assert.NotNull(pending.ConsentNonce);
  }

  /// <summary>
  /// The whole point of the change: a code already holding a technician admits another one, and the
  /// first viewer is untouched.
  /// </summary>
  [Fact]
  public async Task TryBeginConsent_WhileAnotherViewerIsPending_BothAreHeldAndSessionStillWaits()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var first = await BeginConsent(session.SessionId, "viewer-conn-1", "First");
    var second = await BeginConsent(session.SessionId, "viewer-conn-2", "Second");

    Assert.NotNull(second);
    var current = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.Equal(2, current?.Viewers.Count);
    Assert.Equal(AssistSessionStatus.WaitingForViewer, current?.Status);
    Assert.Equal(
      AssistViewerStatus.PendingConsent,
      current?.Viewers.Single(x => x.ViewerId == first.ViewerId).Status);
  }

  [Fact]
  public async Task TryBeginConsent_WithAnotherTenantId_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    _ = await BeginConsent(session.SessionId, "viewer-conn-1");

    var pending = await _cache.TryBeginConsent(
      session.SessionId,
      Guid.NewGuid(),
      "viewer-conn-2",
      Guid.NewGuid(),
      "Jane",
      null,
      ct);

    Assert.Null(pending);
    Assert.Single((await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers ?? []);
  }

  /// <summary>
  /// Pins the tenant filter on the code lookup: once a session is bound, its code resolves for the
  /// tenant that owns it and not for any other, so a technician cannot enter another tenant's code.
  /// </summary>
  [Fact]
  public async Task TryGetByCode_SessionBoundToAnotherTenant_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var tenantA = Guid.NewGuid();
    var tenantB = Guid.NewGuid();
    var session = await _cache.Create("assist-conn-1", ct);
    _ = await _cache.TryBeginConsent(
      session.SessionId, tenantA, "viewer-conn-1", Guid.NewGuid(), "Jane", null, ct);

    var ownTenant = await _cache.TryGetByCode(session.Code, tenantA, ct);
    var otherTenant = await _cache.TryGetByCode(session.Code, tenantB, ct);

    Assert.Equal(session.SessionId, ownTenant?.SessionId);
    Assert.Null(otherTenant);
  }

  [Fact]
  public async Task TryGetByCode_UnknownCode_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    _ = await _cache.Create("assist-conn-1", ct);

    Assert.Null(await _cache.TryGetByCode("000000000", _tenantId, ct));
  }

  /// <summary>
  /// Pins the lookup disconnect cleanup depends on: given only the hub connection that went away, the
  /// session holding that viewer is findable.
  /// </summary>
  [Fact]
  public async Task TryGetByViewerConnectionId_HoldsThatViewer_ReturnsSession()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    _ = await BeginConsent(session.SessionId, "viewer-conn-1");
    _ = await _cache.Create("assist-conn-2", ct);

    var found = await _cache.TryGetByViewerConnectionId("viewer-conn-1", ct);

    Assert.Equal(session.SessionId, found?.SessionId);
    Assert.Null(await _cache.TryGetByViewerConnectionId("viewer-conn-none", ct));
  }

  /// <summary>
  /// Pins that an approval makes the tenant permanent. Once the customer has let someone in, the
  /// code stays with that organization even after everyone leaves, so a second organization cannot
  /// take over a support call that already happened.
  /// </summary>
  [Fact]
  public async Task TryRemoveViewer_AfterAnApproval_KeepsTheTenant()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");
    var active = await _cache.TryActivate(session.SessionId, _tenantId, pending.ViewerId, pending.ConsentNonce!.Value, ct);

    _ = await _cache.TryRemoveViewer(session.SessionId, _tenantId, active!.ViewerId, ct);

    Assert.Equal(_tenantId, (await _cache.TryGet(session.SessionId, _tenantId, ct))?.TenantId);
    Assert.Null(await _cache.TryGetByCode(session.Code, Guid.NewGuid(), ct));
  }

  [Fact]
  public async Task TryRemoveViewer_LastActiveViewer_PutsTheCodeBackToWaitingOnAFreshClock()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");
    var active = await _cache.TryActivate(session.SessionId, _tenantId, pending.ViewerId, pending.ConsentNonce!.Value, ct);
    var activatedAt = (await _cache.TryGet(session.SessionId, _tenantId, ct))?.StatusChangedAt;

    _timeProvider.Advance(TimeSpan.FromMinutes(7));
    var removed = await _cache.TryRemoveViewer(session.SessionId, _tenantId, active!.ViewerId, ct);

    var current = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.NotNull(removed);
    Assert.Empty(current?.Viewers ?? []);
    Assert.Equal(AssistSessionStatus.WaitingForViewer, current?.Status);
    Assert.Equal(_timeProvider.GetUtcNow(), current?.StatusChangedAt);
    Assert.True(current?.StatusChangedAt > activatedAt);
  }

  [Fact]
  public async Task TryRemoveViewer_WithOtherViewersStillActive_KeepsTheSessionActive()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var first = await BeginConsent(session.SessionId, "viewer-conn-1");
    _ = await _cache.TryActivate(session.SessionId, _tenantId, first.ViewerId, first.ConsentNonce!.Value, ct);
    var second = await BeginConsent(session.SessionId, "viewer-conn-2");
    _ = await _cache.TryActivate(session.SessionId, _tenantId, second.ViewerId, second.ConsentNonce!.Value, ct);

    _ = await _cache.TryRemoveViewer(session.SessionId, _tenantId, first.ViewerId, ct);

    var current = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.Equal([second.ViewerId], current?.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.Active, current?.Status);
  }

  [Fact]
  public async Task TryRemove_MatchingStatusAndTimestamp_RemovesSession()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);

    var removed = await _cache.TryRemove(
      session.SessionId,
      AssistSessionStatus.WaitingForViewer,
      session.StatusChangedAt,
      ct);

    Assert.NotNull(removed);
    Assert.Null(await _cache.TryGet(session.SessionId, _tenantId, ct));
  }

  [Fact]
  public async Task TryRemove_SessionTransitionedSinceSnapshot_ReturnsNullAndKeepsSession()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");
    _ = await _cache.TryActivate(session.SessionId, _tenantId, pending.ViewerId, pending.ConsentNonce!.Value, ct);

    var removed = await _cache.TryRemove(
      session.SessionId,
      AssistSessionStatus.WaitingForViewer,
      session.StatusChangedAt,
      ct);

    Assert.Null(removed);
    Assert.Equal(AssistSessionStatus.Active, (await _cache.TryGet(session.SessionId, _tenantId, ct))?.Status);
  }

  [Fact]
  public async Task TryRemove_ViewerJoinedSinceSnapshot_ReturnsNullAndKeepsSession()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var joined = await BeginConsent(session.SessionId, "viewer-conn-1");

    // A consent join leaves status and timestamp untouched, so only the viewer count distinguishes
    // this session from the empty one the caller decided to remove.
    var removed = await _cache.TryRemove(
      session.SessionId,
      AssistSessionStatus.WaitingForViewer,
      session.StatusChangedAt,
      ct);

    Assert.Null(removed);
    var current = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.Equal([joined.ViewerId], current?.Viewers.Select(x => x.ViewerId).ToList());
  }

  /// <summary>
  /// Pins that a requester who never got in does not own the customer's code. The customer may have
  /// read it to the wrong organization, or the prompt may have expired, and the technician they
  /// actually meant has to be able to use the same code.
  /// </summary>
  [Fact]
  public async Task TryReturnViewerToWaiting_LastPendingViewer_ReleasesTheTenant()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var declined = await BeginConsent(session.SessionId, "viewer-conn-1");

    _ = await _cache.TryReturnViewerToWaiting(
      session.SessionId, _tenantId, declined.ViewerId, declined.ConsentNonce!.Value, ct);

    var current = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.Null(current?.TenantId);
    Assert.NotNull(await _cache.TryGetByCode(session.Code, Guid.NewGuid(), ct));
  }

  /// <summary>
  /// Pins that dropping one viewer leaves the others alone, which is what keeps a declined technician
  /// from ending everyone else's session.
  /// </summary>
  [Fact]
  public async Task TryReturnViewerToWaiting_RemovesOnlyThatViewer()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var declined = await BeginConsent(session.SessionId, "viewer-conn-1", "Jane", email: "jane@example.com");
    var staying = await BeginConsent(session.SessionId, "viewer-conn-2", "Raj");

    var removed = await _cache.TryReturnViewerToWaiting(
      session.SessionId,
      _tenantId,
      declined.ViewerId,
      declined.ConsentNonce!.Value,
      ct);

    Assert.NotNull(removed);
    Assert.Equal(declined.ViewerId, removed.ViewerId);
    Assert.Equal("jane@example.com", removed.Email);
    var current = await _cache.TryGet(session.SessionId, _tenantId, ct);
    Assert.Equal([staying.ViewerId], current?.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.WaitingForViewer, current?.Status);
  }

  [Fact]
  public async Task TryReturnViewerToWaiting_WhenViewerAlreadyActive_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");
    var active = await _cache.TryActivate(session.SessionId, _tenantId, pending.ViewerId, pending.ConsentNonce!.Value, ct);

    // A running session is ended through TryRemoveViewer, not by answering a prompt that is
    // already spent.
    Assert.Null(await _cache.TryReturnViewerToWaiting(
      session.SessionId,
      _tenantId,
      active!.ViewerId,
      Guid.NewGuid(),
      ct));
    Assert.Single((await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers ?? []);
  }

  [Fact]
  public async Task TryReturnViewerToWaiting_WithStaleConsentNonce_ReturnsNull()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.Create("assist-conn-1", ct);
    var pending = await BeginConsent(session.SessionId, "viewer-conn-1");

    Assert.Null(await _cache.TryReturnViewerToWaiting(
      session.SessionId,
      _tenantId,
      pending.ViewerId,
      Guid.NewGuid(),
      ct));
    Assert.Single((await _cache.TryGet(session.SessionId, _tenantId, ct))?.Viewers ?? []);
  }

  private async Task<AssistViewer> BeginConsent(
    Guid sessionId,
    string viewerConnectionId,
    string displayName = "Jane",
    Guid? userId = null,
    string? email = null)
  {
    var viewer = await _cache.TryBeginConsent(
      sessionId,
      _tenantId,
      viewerConnectionId,
      userId ?? Guid.NewGuid(),
      displayName,
      email,
      TestContext.Current.CancellationToken);

    return viewer ?? throw new InvalidOperationException("Expected the viewer to be admitted.");
  }
}
