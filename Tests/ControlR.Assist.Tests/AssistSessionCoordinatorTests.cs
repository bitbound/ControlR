using ControlR.Assist.Services;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Avalonia.Theming;
using ControlR.Libraries.Signalr.Client;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Assist.Tests;

public class AssistSessionCoordinatorTests
{
  [Fact]
  public async Task Connect_CallerCancelsDuringHandshake_ReturnsToDisconnected()
  {
    var hub = new FakeHubClient
    {
      HangConnect = true
    };
    var controller = CreateController(hub);

    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
    var connected = await RunWithinTimeout(controller.Connect("server.example.com", cts.Token));

    Assert.False(connected);
    Assert.Equal(AssistSessionState.Disconnected, controller.State);
    Assert.Equal(Localization.StatusConnectCancelled, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_ServerBaseAccepted_ConnectsToTheAssistHubPath()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));

    // The typed client treats this Uri as the hub address as-is, so a missing path sends the
    // negotiation to the server root.
    Assert.Equal(new Uri("https://server.example.com/hubs/assist"), hub.LastHubEndpoint);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task EndSession_ReentrantServerNotification_CompletesWithoutDeadlock()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    hub.OnEndSession = sessionId =>
      controller.HandleSessionEnded(new(sessionId, AssistSessionEndedReason.EndedByPeer));

    await ActivateSession(controller, hub, Guid.NewGuid());

    await RunWithinTimeout(controller.EndSession());

    Assert.Equal(AssistSessionState.Ready, controller.State);
    Assert.False(string.IsNullOrEmpty(controller.Code));
    Assert.True(hub.EndSessionCallCount >= 1);
    Assert.True(hub.CreateSessionCallCount >= 2);

    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task EndSession_WithAPromptQueuedAndALiveResponder_EndsTheSession()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var connectedId = Guid.NewGuid();
    var queuedId = Guid.NewGuid();

    // Jane is approved and connected, then Raj queues behind her. The pending prompt moves the state
    // to PendingConsent even though Jane's responder is still up.
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, connectedId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, queuedId, "Raj")));
    await RunWithinTimeout(controller.RespondToConsent(connectedId, approved: true));
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(sessionId, connectedId, "token", "Jane", "jane@example.com")));
    await WaitFor(() => controller.ActiveViewers.Count == 1);
    Assert.Equal(AssistSessionState.PendingConsent, controller.State);

    // The customer's explicit End must still end a live session whose state a queued joiner moved off
    // Active. Gating on State alone would silently do nothing here.
    await RunWithinTimeout(controller.EndSession());

    Assert.Equal(AssistSessionState.Ready, controller.State);
    Assert.Empty(controller.ActiveViewers);
    Assert.Equal(0, controller.PendingConsentCount);
    Assert.True(hub.EndSessionCallCount >= 1);
    Assert.True(hub.CreateSessionCallCount >= 2);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentCancelled_MatchingPendingSession_ClearsConsentAndGoesReady()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var viewerId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, viewerId)));
    await WaitForState(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentCancelled(new(sessionId, viewerId)));
    await WaitForState(controller, AssistSessionState.Ready);
    Assert.Null(controller.PendingSessionId);
    Assert.Equal(Localization.StatusConsentCancelled, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentCancelled_QueuedJoinerLeaves_RaisesStateChangedForTheRemainingCount()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);
    var stateChanges = 0;
    controller.StateChanged += () => stateChanges++;

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var frontId = Guid.NewGuid();
    var queuedId = Guid.NewGuid();

    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, frontId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, queuedId, "Raj")));
    await WaitFor(() => controller.PendingConsentCount == 2);
    stateChanges = 0;

    await RunWithinTimeout(controller.HandleConsentCancelled(new(sessionId, queuedId)));
    await WaitFor(() => controller.PendingConsentCount == 1);

    Assert.Equal(frontId, controller.PendingConsentViewerId);
    Assert.True(stateChanges > 0, "The count changed, so the modal has to be told to redraw it.");
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentCancelled_StaleSession_IsIgnored()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(hub.LastSessionId, Guid.NewGuid())));
    await WaitForState(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentCancelled(new(Guid.NewGuid(), Guid.NewGuid())));

    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentRequested_SecondJoiner_QueuesBehindTheFirstPrompt()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();

    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, firstId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));
    await WaitFor(() => controller.PendingConsentCount == 2);

    // The customer answers one joiner per round trip, so the second waits rather than replacing the
    // prompt already on screen.
    Assert.Equal(firstId, controller.PendingConsentViewerId);
    Assert.Equal(2, controller.PendingConsentCount);
    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentTimedOut_MatchingPendingSession_ClearsConsentAndGoesReady()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var viewerId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, viewerId)));
    await WaitForState(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentTimedOut(new(sessionId, viewerId)));
    await WaitForState(controller, AssistSessionState.Ready);
    Assert.Null(controller.PendingSessionId);
    Assert.Equal(Localization.StatusConsentTimedOut, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentTimedOut_StaleSession_IsIgnored()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(hub.LastSessionId, Guid.NewGuid())));
    await WaitForState(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentTimedOut(new(Guid.NewGuid(), Guid.NewGuid())));

    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Theory]
  [InlineData(AssistSessionEndedReason.EndedByPeer, "The technician ended the session.")]
  [InlineData(AssistSessionEndedReason.PeerDisconnected, "The technician disconnected.")]
  [InlineData(AssistSessionEndedReason.AccessCodeExpired, "Your access code expired. Reconnect to get a new one.")]
  [InlineData(AssistSessionEndedReason.SessionExpired, "The support session expired.")]
  public async Task HandleSessionEnded_UsesTheLocalizedMessageForTheReason(
    AssistSessionEndedReason reason,
    string expectedMessage)
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    await ActivateSession(controller, hub, Guid.NewGuid());
    await WaitForState(controller, AssistSessionState.Active);

    await RunWithinTimeout(controller.HandleSessionEnded(new(hub.LastSessionId, reason)));
    await WaitForState(controller, AssistSessionState.Ready);

    Assert.Equal(expectedMessage, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleSessionStarted_HostFailsForOneJoiner_KeepsTheOtherViewerAndTheCode()
  {
    var hub = new FakeHubClient();
    var failingId = Guid.NewGuid();
    var controller = CreateController(hub, new SelectiveFailingHostFactory(failingId));

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var stayingId = Guid.NewGuid();

    await ActivateSession(controller, hub, stayingId);
    await WaitFor(() => controller.ActiveViewers.Count == 1);

    // A second joiner is approved, but its responder host fails to start. That must retire only this
    // joiner, not take the working viewer down or mint a fresh code.
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(sessionId, failingId, "token", "Raj", "raj@example.com")));

    // The start push only posts to the work queue, and it sets Active before the host start fails.
    // Drain the queue with a benign removal so the assertions see the settled state, not that transient.
    await RunWithinTimeout(controller.RemoveViewer(Guid.NewGuid()));

    Assert.Equal([stayingId], controller.ActiveViewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionState.Active, controller.State);
    Assert.Equal(sessionId, hub.LastSessionId);
    Assert.Equal(1, hub.CreateSessionCallCount);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleSessionStarted_ViewerWithoutADisplayName_UsesTheMidSentenceLabel()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));

    await RunWithinTimeout(controller.HandleSessionStarted(
      new(hub.LastSessionId, Guid.NewGuid(), "token", string.Empty, "tech@example.com")));
    await WaitForState(controller, AssistSessionState.Active);

    // The label sits mid-sentence here, so it must be the lowercase variant rather than the
    // sentence-initial one the consent prompt and the roster use.
    Assert.Equal("Connected to a technician.", controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleSessionStarted_WithAJoinerStillQueued_KeepsTheConsentModalForTheNext()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();

    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, firstId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));
    await RunWithinTimeout(controller.RespondToConsent(firstId, approved: true));

    // The approved joiner's start push arrives while the second is still queued. Dropping to Active
    // here would hide the promoted prompt and leave the second joiner invisible until it times out.
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(sessionId, firstId, "token", "Jane", "jane@example.com")));
    await WaitFor(() => controller.ActiveViewers.Count == 1);

    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    Assert.Equal(secondId, controller.PendingConsentViewerId);
    Assert.Equal(1, controller.PendingConsentCount);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleViewerEnded_ApprovedJoinerRetiredBeforeItsStart_SettlesActiveForTheRemainingViewer()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var workingId = Guid.NewGuid();
    var retiredId = Guid.NewGuid();

    await ActivateSession(controller, hub, workingId);
    await WaitFor(() => controller.ActiveViewers.Count == 1);

    // A second joiner is approved, then drops before its start push is processed. The server retires
    // it as viewer-ended because it was already active, while the first viewer keeps its responder.
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, retiredId, "Raj")));
    await RunWithinTimeout(controller.RespondToConsent(retiredId, approved: true));
    await RunWithinTimeout(controller.HandleViewerEnded(
      new(sessionId, retiredId, AssistSessionEndedReason.PeerDisconnected)));

    // The viewer-ended push only posts to the work queue, and its item empties the prompt list before
    // it settles the state, so polling either one can land on that transient. Drain the queue with a
    // benign removal so the assertions see the settled state.
    await RunWithinTimeout(controller.RemoveViewer(Guid.NewGuid()));

    // The modal must not strand over a live session with no joiner behind it.
    Assert.Equal(AssistSessionState.Active, controller.State);
    Assert.Null(controller.PendingConsentViewerId);
    Assert.Equal([workingId], controller.ActiveViewers.Select(x => x.ViewerId).ToList());
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Theory]
  [InlineData(AssistSessionEndedReason.EndedByPeer)]
  [InlineData(AssistSessionEndedReason.PeerDisconnected)]
  [InlineData(AssistSessionEndedReason.SessionExpired)]
  public async Task HandleViewerEnded_LastViewer_KeepsTheStatusViewerScoped(
    AssistSessionEndedReason reason)
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var viewerId = Guid.NewGuid();
    await ActivateSession(controller, hub, viewerId);
    await WaitForState(controller, AssistSessionState.Active);

    await RunWithinTimeout(controller.HandleViewerEnded(
      new(hub.LastSessionId, viewerId, reason)));
    await WaitForState(controller, AssistSessionState.Ready);

    // The idle screen must acknowledge the removal rather than still read "Connected to Jane."
    // A per-viewer end must not read as the whole session ending while the code stays live.
    Assert.Equal("The technician disconnected.", controller.StatusMessage);
    Assert.False(string.IsNullOrEmpty(controller.Code));
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleViewerEnded_LeavesTheOtherViewersSessionRunning()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();
    await ActivateSession(controller, hub, firstId);
    await ActivateSession(controller, hub, secondId, email: "raj@example.com");
    await WaitFor(() => controller.ActiveViewers.Count == 2);

    await RunWithinTimeout(controller.HandleViewerEnded(
      new(sessionId, firstId, AssistSessionEndedReason.EndedByPeer)));
    await WaitFor(() => controller.ActiveViewers.Count == 1);

    // One pairing ending must not cost the customer the code or the other technician's session.
    Assert.Equal([secondId], controller.ActiveViewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionState.Active, controller.State);
    Assert.Equal(hub.LastSessionId, sessionId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HubInvokeThatNeverReturns_FailsWithStatusInsteadOfHanging()
  {
    var hub = new FakeHubClient
    {
      HangCreateSession = true,
    };
    var controller = CreateController(hub);

    var connected = await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None));

    Assert.False(connected);
    Assert.Equal(AssistSessionState.Disconnected, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RemoveViewer_CallsTheHubForThatViewerAlone()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    await ActivateSession(controller, hub, Guid.NewGuid());
    var removeMe = Guid.NewGuid();
    await ActivateSession(controller, hub, removeMe, email: "raj@example.com");
    await WaitFor(() => controller.ActiveViewers.Count == 2);

    await RunWithinTimeout(controller.RemoveViewer(removeMe));

    Assert.Equal(1, hub.RemoveViewerCallCount);
    Assert.Equal(removeMe, hub.LastRemovedViewerId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RespondToConsent_DecliningTheFrontPrompt_PromotesTheNextJoiner()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, firstId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));

    await RunWithinTimeout(controller.RespondToConsent(firstId, approved: false));

    Assert.Equal(1, hub.ConsentResponseCallCount);
    Assert.Equal(secondId, controller.PendingConsentViewerId);
    Assert.Equal(1, controller.PendingConsentCount);
    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RespondToConsent_ForwardsThePendingConsentNonce()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var nonce = Guid.NewGuid();
    var viewerId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(
      ConsentRequest(hub.LastSessionId, viewerId, nonce: nonce)));
    await WaitForState(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.RespondToConsent(viewerId, true));

    Assert.Equal(nonce, hub.LastConsentNonce);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RespondToConsent_RoutesToTheChosenViewer_NotTheFrontOfTheQueue()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var frontId = Guid.NewGuid();
    var secondId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, frontId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));

    // The customer answered Raj's prompt while Jane sits at the front. The answer must reach Raj, not
    // whoever happens to be at the front when the queued item runs.
    await RunWithinTimeout(controller.RespondToConsent(secondId, approved: true));

    Assert.Equal(1, hub.ConsentResponseCallCount);
    Assert.Equal(secondId, hub.LastConsentViewerId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RespondToConsent_SecondQueuedResponse_IsIgnored()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.Connect("server.example.com", CancellationToken.None)));
    var viewerId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(hub.LastSessionId, viewerId)));
    await WaitForState(controller, AssistSessionState.PendingConsent);

    // Queue accept and decline back-to-back without awaiting, as double-clicking the consent
    // modal does. Only the first response may reach the server. A queued decline that lands
    // after the server already activated the session would tear the new session down.
    var accept = controller.RespondToConsent(viewerId, true);
    var decline = controller.RespondToConsent(viewerId, false);
    await RunWithinTimeout(accept);
    await RunWithinTimeout(decline);

    Assert.Equal(1, hub.ConsentResponseCallCount);
    Assert.True(hub.LastConsentApproved);
    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  private static async Task ActivateSession(
    AssistSessionCoordinator controller,
    FakeHubClient hub,
    Guid viewerId,
    string? email = "jane@example.com")
  {
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(hub.LastSessionId, viewerId, "token", "Jane", email)));

    await WaitForState(controller, AssistSessionState.Active);
  }

  private static AssistConsentRequestedDto ConsentRequest(
    Guid sessionId,
    Guid viewerId,
    string name = "Jane",
    string? email = null,
    Guid? nonce = null) =>
    new(sessionId, viewerId, name, email, nonce ?? Guid.NewGuid());

  private static AssistSessionCoordinator CreateController(FakeHubClient hub) =>
    CreateController(hub, new FakeHostFactory(), new FakeSettingsService());

  private static AssistSessionCoordinator CreateController(FakeHubClient hub, IAssistSessionHostFactory hostFactory) =>
    CreateController(hub, hostFactory, new FakeSettingsService());

  private static AssistSessionCoordinator CreateController(
    FakeHubClient hub,
    IAssistSessionHostFactory hostFactory,
    FakeSettingsService settings) =>
    new(
      hub,
      hostFactory,
      settings,
      NullLogger<AssistSessionCoordinator>.Instance);

  private static async Task RunWithinTimeout(Task task)
  {
    var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30)));
    Assert.True(ReferenceEquals(completed, task), "The operation did not complete within the timeout.");
    await task;
  }

  private static async Task<T> RunWithinTimeout<T>(Task<T> task)
  {
    var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30)));
    Assert.True(ReferenceEquals(completed, task), "The operation did not complete within the timeout.");
    return await task;
  }

  private static async Task RunWithinTimeout(ValueTask valueTask) => await RunWithinTimeout(valueTask.AsTask());

  /// <summary>
  /// Waits for the coordinator's work queue to catch up with something a hub push posted. Push
  /// handlers only queue work, so asserting on coordinator state straight after a push races it.
  /// </summary>
  private static async Task WaitFor(Func<bool> condition)
  {
    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
    while (!condition() && DateTime.UtcNow < deadline)
    {
      await Task.Delay(25);
    }

    Assert.True(condition());
  }

  private static async Task WaitForState(AssistSessionCoordinator controller, AssistSessionState expected)
  {
    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
    while (controller.State != expected && DateTime.UtcNow < deadline)
    {
      await Task.Delay(25);
    }

    Assert.Equal(expected, controller.State);
  }

  private sealed class FailingHostedService : IHostedService
  {
    public Task StartAsync(CancellationToken cancellationToken) =>
      throw new InvalidOperationException("The relay could not be reached.");

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
  }
  private sealed class FakeHostFactory : IAssistSessionHostFactory
  {
    public IHost CreateSessionHost(AssistSessionRequest request) => Host.CreateApplicationBuilder().Build();
  }
  private sealed class FakeHubClient : IHubConnection<IAssistHub>, IAssistHub
  {
    private Guid _lastSessionId = Guid.NewGuid();

    event Func<Exception?, Task>? IHubConnection<IAssistHub>.Closed { add { } remove { } }
    event Func<Exception, Task>? IHubConnection<IAssistHub>.ConnectThrew { add { } remove { } }
    event Func<string?, Task>? IHubConnection<IAssistHub>.Reconnected { add { } remove { } }
    event Func<Exception?, Task>? IHubConnection<IAssistHub>.Reconnecting { add { } remove { } }

    public string? ConnectionId => "test-connection";
    public HubConnectionState ConnectionState => HubConnectionState.Connected;
    public int ConsentResponseCallCount { get; private set; }
    public int CreateSessionCallCount { get; private set; }
    public int EndSessionCallCount { get; private set; }
    public bool HangConnect { get; init; }
    public bool HangCreateSession { get; init; }
    public bool IsConnected => true;
    public bool LastConsentApproved { get; private set; }
    public Guid LastConsentNonce { get; private set; }
    public Guid LastConsentViewerId { get; private set; }
    public Uri? LastHubEndpoint { get; private set; }
    public Guid LastRemovedViewerId { get; private set; }
    public Guid LastSessionId => _lastSessionId;
    public Action<Guid>? OnEndSession { get; set; }
    public int RemoveViewerCallCount { get; private set; }
    public IAssistHub Server => this;

    public Task<HubResult> CancelAssistConsent(CancelAssistConsentRequestDto request) =>
      Task.FromResult(HubResult.Ok());

    public async Task<bool> Connect(
      Uri hubEndpoint,
      bool autoRetry,
      Action<HttpConnectionOptions>? configure = null,
      CancellationToken cancellationToken = default)
    {
      LastHubEndpoint = hubEndpoint;

      if (HangConnect)
      {
        // Simulates a server that keeps the hub retrying. Only the caller's token ends the attempt.
        await Task.Delay(Timeout.Infinite, cancellationToken);
      }

      return true;
    }

    public async Task<HubResult<CreateAssistSessionResponseDto>> CreateAssistSession()
    {
      CreateSessionCallCount++;

      if (HangCreateSession)
      {
        // Simulates an unresponsive server. The coordinator's own invoke timeout must unstick it.
        await Task.Delay(Timeout.Infinite);
      }

      _lastSessionId = Guid.NewGuid();
      return HubResult.Ok(new CreateAssistSessionResponseDto("123456789", _lastSessionId));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public Task<HubResult> EndAssistSession(EndAssistSessionRequestDto request)
    {
      EndSessionCallCount++;

      // Reproduces the end-session race. The server-side ended notification arrives while the
      // end call is still in flight. Handlers must not wedge the coordinator.
      OnEndSession?.Invoke(request.SessionId);
      return Task.FromResult(HubResult.Ok());
    }

    public Task<HubResult<JoinAssistSessionResponseDto>> JoinAssistSession(JoinAssistSessionRequestDto request) =>
      Task.FromResult(HubResult.Fail<JoinAssistSessionResponseDto>("The assist app never joins a session."));

    public Task<HubResult> RemoveAssistViewer(RemoveAssistViewerRequestDto request)
    {
      RemoveViewerCallCount++;
      LastRemovedViewerId = request.ViewerId;
      return Task.FromResult(HubResult.Ok());
    }

    public Task<HubResult> RespondToAssistConsent(RespondToAssistConsentRequestDto request)
    {
      ConsentResponseCallCount++;
      LastConsentApproved = request.Approved;
      LastConsentNonce = request.ConsentNonce;
      LastConsentViewerId = request.ViewerId;
      return Task.FromResult(HubResult.Ok());
    }

    public Task Send(string methodName, object?[] args, CancellationToken cancellationToken = default) =>
      Task.CompletedTask;

    public Task WaitForConnected(CancellationToken cancellationToken) => Task.CompletedTask;
  }

  /// <summary>
  /// Holds the settings between reads the way the saved file does. Each read hands out a copy,
  /// matching the real service, which deserializes a fresh object every time.
  /// </summary>
  private sealed class FakeSettingsService : IAssistSettingsService
  {
    private AssistAppSettings _settings = new();

    public string? GetLanguage() => null;

    public AssistAppSettings GetSettings() => Copy(_settings);

    public AvaloniaThemeMode GetThemeMode() => _settings.Theme;

    public Task SaveAsync(AssistAppSettings settings, CancellationToken cancellationToken)
    {
      _settings = Copy(settings);
      return Task.CompletedTask;
    }

    public void SetLanguage(string? language)
    {
    }

    public void SetThemeMode(AvaloniaThemeMode mode)
    {
    }

    private static AssistAppSettings Copy(AssistAppSettings source) =>
      new()
      {
        Language = source.Language,
        ServerUrl = source.ServerUrl,
        Theme = source.Theme
      };
  }

  /// <summary>
  /// Faults one named viewer's responder while everyone else gets a normal host, so a test can fail
  /// one joiner's start while another keeps running.
  /// </summary>
  private sealed class SelectiveFailingHostFactory(Guid failForViewerId) : IAssistSessionHostFactory
  {
    public IHost CreateSessionHost(AssistSessionRequest request) =>
      request.ViewerId == failForViewerId
        ? new HostBuilder().ConfigureServices(services => services.AddHostedService<FailingHostedService>()).Build()
        : Host.CreateApplicationBuilder().Build();
  }
}
