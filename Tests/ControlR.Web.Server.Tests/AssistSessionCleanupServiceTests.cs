using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.Hosting;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Services.Assist;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Web.Server.Tests;

public class AssistSessionCleanupServiceTests
{
  private readonly Mock<IAssistHubClient> _assistClientProxy = new();
  private readonly AssistSessionCache _cache;
  private readonly Mock<IHubClients<IAssistHubClient>> _hubClients = new();
  private readonly Mock<IHubContext<AssistHub, IAssistHubClient>> _hubContext = new();
  private readonly Mock<IAssistHubClient> _secondViewerClientProxy = new();
  private readonly Guid _tenantId = Guid.NewGuid();
  private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
  private readonly Mock<IAssistHubClient> _viewerClientProxy = new();

  public AssistSessionCleanupServiceTests()
  {
    _cache = new AssistSessionCache(_timeProvider);
    _ = _hubClients.Setup(c => c.Client("assist-conn-1")).Returns(_assistClientProxy.Object);
    _ = _hubClients.Setup(c => c.Client("viewer-conn-1")).Returns(_viewerClientProxy.Object);
    _ = _hubClients.Setup(c => c.Client("viewer-conn-2")).Returns(_secondViewerClientProxy.Object);
    _ = _hubContext.Setup(c => c.Clients).Returns(_hubClients.Object);
  }

  [Fact]
  public async Task HandleElapsed_ActiveViewerAgedPerPeer_LateJoinerKeepsRunning()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    var early = await BeginConsentAsync(session.SessionId, "viewer-conn-1");
    _ = await _cache.TryActivateAsync(session.SessionId, _tenantId, early.ViewerId, early.ConsentNonce!.Value, ct);
    _timeProvider.Advance(TimeSpan.FromHours(11));
    var late = await BeginConsentAsync(session.SessionId, "viewer-conn-2");
    _ = await _cache.TryActivateAsync(session.SessionId, _tenantId, late.ViewerId, late.ConsentNonce!.Value, ct);
    _timeProvider.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(5));

    await RunCleanup();

    // The early peer is past its own 12 hours, the late joiner is not. The session clock counted from
    // the first activation must not sever the joiner who arrived eleven hours later.
    var current = await _cache.TryGetAsync(session.SessionId, tenantId: null, ct);
    Assert.NotNull(current);
    Assert.Equal([late.ViewerId], current.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.Active, current.Status);
    _viewerClientProxy.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.SessionExpired)),
      Times.Once);
    _secondViewerClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    _assistClientProxy.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto => dto.ViewerId == early.ViewerId)),
      Times.Once);
  }

  [Fact]
  public async Task HandleElapsed_ActiveViewersExpired_AgesEachPeerAndReturnsTheCodeToWaiting()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    var first = await BeginConsentAsync(session.SessionId, "viewer-conn-1");
    _ = await _cache.TryActivateAsync(session.SessionId, _tenantId, first.ViewerId, first.ConsentNonce!.Value, ct);
    var second = await BeginConsentAsync(session.SessionId, "viewer-conn-2");
    _ = await _cache.TryActivateAsync(session.SessionId, _tenantId, second.ViewerId, second.ConsentNonce!.Value, ct);
    _timeProvider.Advance(TimeSpan.FromHours(13));

    await RunCleanup();

    // Each peer ages on its own clock and is told its pairing ended. The code returns to waiting for
    // reuse rather than the whole session being torn down, matching how a disconnect leaves it.
    var current = await _cache.TryGetAsync(session.SessionId, tenantId: null, ct);
    Assert.NotNull(current);
    Assert.Empty(current.Viewers);
    Assert.Equal(AssistSessionStatus.WaitingForViewer, current.Status);
    foreach (var client in new[] { _viewerClientProxy, _secondViewerClientProxy })
    {
      client.Verify(
        c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
          dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.SessionExpired)),
        Times.Once);
    }

    _assistClientProxy.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto => dto.ViewerId == first.ViewerId)),
      Times.Once);
    _assistClientProxy.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto => dto.ViewerId == second.ViewerId)),
      Times.Once);
    _assistClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
  }

  [Fact]
  public async Task HandleElapsed_ConsentExpired_NotifiesViewerAndAssistAndDropsTheViewer()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    var pending = await BeginConsentAsync(session.SessionId, "viewer-conn-1");
    _timeProvider.Advance(TimeSpan.FromMinutes(2));

    await RunCleanup();

    var current = await _cache.TryGetAsync(session.SessionId, tenantId: null, ct);
    Assert.Empty(current?.Viewers ?? []);
    Assert.Equal(AssistSessionStatus.WaitingForViewer, current?.Status);
    _viewerClientProxy.Verify(
      c => c.AssistConsentResponded(It.Is<AssistConsentRespondedDto>(dto =>
        dto.SessionId == session.SessionId &&
        dto.ViewerId == pending.ViewerId &&
        !dto.Approved &&
        dto.Reason == AssistConsentRespondedReason.TimedOut)),
      Times.Once);
    _assistClientProxy.Verify(
      c => c.AssistConsentTimedOut(It.Is<AssistConsentTimedOutDto>(dto =>
        dto.SessionId == session.SessionId && dto.ViewerId == pending.ViewerId)),
      Times.Once);
  }

  [Fact]
  public async Task HandleElapsed_ConsentNotYetExpired_KeepsTheViewerAndSendsNothing()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    _ = await BeginConsentAsync(session.SessionId, "viewer-conn-1");
    _timeProvider.Advance(TimeSpan.FromSeconds(30));

    await RunCleanup();

    var current = await _cache.TryGetAsync(session.SessionId, tenantId: null, ct);
    Assert.Equal(AssistViewerStatus.PendingConsent, current?.Viewers.Single().Status);
    _viewerClientProxy.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
    _viewerClientProxy.Verify(c => c.AssistConsentTimedOut(It.IsAny<AssistConsentTimedOutDto>()), Times.Never);
    _assistClientProxy.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
    _assistClientProxy.Verify(c => c.AssistConsentTimedOut(It.IsAny<AssistConsentTimedOutDto>()), Times.Never);
  }

  /// <summary>
  /// Pins the split clocks. A joiner nobody answers ages out on the minute consent clock, while the
  /// technician already working keeps running on the session clock. Before the split, one stale prompt
  /// decided the fate of the whole session.
  /// </summary>
  [Fact]
  public async Task HandleElapsed_StalePromptBesideAnActiveViewer_AgesOnlyThePrompt()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    var working = await BeginConsentAsync(session.SessionId, "viewer-conn-1");
    _ = await _cache.TryActivateAsync(session.SessionId, _tenantId, working.ViewerId, working.ConsentNonce!.Value, ct);
    var waitingTooLong = await BeginConsentAsync(session.SessionId, "viewer-conn-2");

    _timeProvider.Advance(TimeSpan.FromMinutes(2));

    await RunCleanup();

    var current = await _cache.TryGetAsync(session.SessionId, tenantId: null, ct);
    Assert.Equal([working.ViewerId], current?.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.Active, current?.Status);
    _secondViewerClientProxy.Verify(
      c => c.AssistConsentResponded(It.Is<AssistConsentRespondedDto>(dto => dto.ViewerId == waitingTooLong.ViewerId)),
      Times.Once);
    _viewerClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    _assistClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
  }

  [Fact]
  public async Task HandleElapsed_ViewerJoinedAfterSnapshot_NotifiesTheViewerFromTheRemovedSession()
  {
    var ct = TestContext.Current.CancellationToken;
    var now = _timeProvider.GetUtcNow();
    var sessionId = Guid.NewGuid();
    var stale = new AssistSession(
      sessionId,
      _tenantId,
      "123456789",
      "assist-conn-1",
      AssistSessionStatus.WaitingForViewer,
      now - TimeSpan.FromMinutes(31),
      now - TimeSpan.FromMinutes(31),
      []);
    var joined = new AssistViewer(
      Guid.NewGuid(),
      "viewer-conn-1",
      Guid.NewGuid().ToString(),
      "Jane",
      null,
      "token",
      AssistViewerStatus.PendingConsent,
      now,
      now,
      Guid.NewGuid());
    var removed = stale with { Viewers = [joined] };

    var cache = new Mock<IAssistSessionCache>();
    _ = cache.Setup(c => c.SnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync([stale]);
    _ = cache.Setup(c => c.TryGetAsync(sessionId, null, It.IsAny<CancellationToken>())).ReturnsAsync(stale);
    _ = cache.Setup(c => c.TryRemoveAsync(
        sessionId,
        AssistSessionStatus.WaitingForViewer,
        stale.StatusChangedAt,
        It.IsAny<CancellationToken>()))
      .ReturnsAsync(removed);

    var service = new TestCleanupService(cache.Object, _hubContext.Object, _timeProvider);
    await service.RunOnce(ct);

    // The viewer joined after the snapshot, so it is only in the session TryRemoveAsync hands back.
    // Notifying from the snapshot would leave that viewer's relay pair streaming with no later sweep.
    _viewerClientProxy.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto => dto.SessionId == sessionId)),
      Times.Once);
  }

  [Fact]
  public async Task HandleElapsed_WaitingExpired_NotifiesAssistEnded()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    _timeProvider.Advance(TimeSpan.FromMinutes(31));

    await RunCleanup();

    Assert.Null(await _cache.TryGetAsync(session.SessionId, tenantId: null, ct));
    _assistClientProxy.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.AccessCodeExpired)),
      Times.Once);
  }

  [Fact]
  public async Task HandleElapsed_WaitingSessionTransitionedSinceSnapshot_IsNotRemovedOrNotified()
  {
    var stale = new AssistSession(
      Guid.NewGuid(),
      _tenantId,
      "123456789",
      "assist-conn-1",
      AssistSessionStatus.WaitingForViewer,
      _timeProvider.GetUtcNow() - TimeSpan.FromMinutes(31),
      _timeProvider.GetUtcNow() - TimeSpan.FromMinutes(31),
      []);

    var cache = new Mock<IAssistSessionCache>();
    _ = cache.Setup(c => c.SnapshotAsync(It.IsAny<CancellationToken>()))
      .ReturnsAsync([stale]);
    _ = cache.Setup(c => c.TryGetAsync(stale.SessionId, null, It.IsAny<CancellationToken>()))
      .ReturnsAsync(stale);
    _ = cache.Setup(c => c.TryRemoveAsync(
        stale.SessionId,
        AssistSessionStatus.WaitingForViewer,
        stale.StatusChangedAt,
        It.IsAny<CancellationToken>()))
      .ReturnsAsync((AssistSession?)null);

    var service = new TestCleanupService(cache.Object, _hubContext.Object, _timeProvider);
    await service.RunOnce(TestContext.Current.CancellationToken);

    cache.Verify(
      c => c.RemoveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
      Times.Never);
    _assistClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    _viewerClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
  }

  [Fact]
  public async Task HandleElapsed_WaitingSessionWithALivePrompt_IsNotSwept()
  {
    var ct = TestContext.Current.CancellationToken;
    var session = await _cache.CreateAsync(_tenantId, "assist-conn-1", ct);
    _timeProvider.Advance(TimeSpan.FromMinutes(29) + TimeSpan.FromSeconds(55));
    _ = await BeginConsentAsync(session.SessionId, "viewer-conn-1");
    _timeProvider.Advance(TimeSpan.FromSeconds(10));

    await RunCleanup();

    // The code is past its 30 minute waiting window, but the prompt joined ten seconds ago and is
    // still live on the consent clock. The waiting sweep must not kill a prompt the customer can answer.
    var current = await _cache.TryGetAsync(session.SessionId, tenantId: null, ct);
    Assert.NotNull(current);
    Assert.Equal(AssistViewerStatus.PendingConsent, Assert.Single(current.Viewers).Status);
    _assistClientProxy.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    _viewerClientProxy.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
  }

  private async Task<AssistViewer> BeginConsentAsync(Guid sessionId, string viewerConnectionId)
  {
    var viewer = await _cache.TryBeginConsentAsync(
      sessionId,
      _tenantId,
      viewerConnectionId,
      Guid.NewGuid(),
      "Jane",
      null,
      TestContext.Current.CancellationToken);

    return viewer ?? throw new InvalidOperationException("Expected the viewer to be admitted.");
  }

  private Task RunCleanup()
  {
    var service = new TestCleanupService(_cache, _hubContext.Object, _timeProvider);
    return service.RunOnce(TestContext.Current.CancellationToken);
  }

  /// <summary>
  /// Exposes the protected periodic tick so tests can drive one cleanup pass directly.
  /// </summary>
  private sealed class TestCleanupService(
    IAssistSessionCache sessionCache,
    IHubContext<AssistHub, IAssistHubClient> assistHub,
    TimeProvider timeProvider)
    : AssistSessionCleanupBackgroundService(sessionCache, assistHub, timeProvider, NullLogger<PeriodicBackgroundService>.Instance)
  {
    public Task RunOnce(CancellationToken cancellationToken) => HandleElapsed(cancellationToken);
  }
}
