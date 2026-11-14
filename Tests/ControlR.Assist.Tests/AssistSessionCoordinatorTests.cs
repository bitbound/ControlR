using ControlR.Assist.Services;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;
using ControlR.Libraries.Api.Contracts.Hubs;
using ControlR.Libraries.Avalonia.Theming;
using ControlR.Libraries.Shared.Primitives;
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
  public async Task ChooseTenant_OfferedTenant_SavesItAndCreatesTheSession()
  {
    var acme = Guid.NewGuid();
    var globex = Guid.NewGuid();
    var hub = new FakeHubClient();
    var settings = new FakeSettingsService();
    var controller = CreateController(
      hub,
      new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(globex, "Globex")] },
      settings);

    Assert.False(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));

    var chosen = await RunWithinTimeout(controller.ChooseTenantAsync(globex, CancellationToken.None));

    Assert.True(chosen);
    Assert.Equal(globex, hub.LastCreateTenantId);
    Assert.Equal(globex, settings.SavedTenantId);
    Assert.Equal(globex, controller.SelectedTenantId);
    Assert.False(controller.RequiresTenantChoice);
    Assert.Equal(AssistSessionState.Ready, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task ChooseTenant_TenantNotOnTheOffer_FailsWithoutCreatingASession()
  {
    var acme = Guid.NewGuid();
    var hub = new FakeHubClient();
    var controller = CreateController(
      hub,
      new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(Guid.NewGuid(), "Globex")] });

    Assert.False(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));

    var chosen = await RunWithinTimeout(controller.ChooseTenantAsync(Guid.NewGuid(), CancellationToken.None));

    // Only a tenant the server named may open a session, and the pick stays up so the customer can
    // answer it correctly.
    Assert.False(chosen);
    Assert.Equal(0, hub.CreateSessionCallCount);
    Assert.True(controller.RequiresTenantChoice);
    Assert.Null(controller.SelectedTenantId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_CallerCancelsDuringHandshake_ReturnsToDisconnected()
  {
    var hub = new FakeHubClient
    {
      HangConnect = true
    };
    var controller = CreateController(hub);

    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
    var connected = await RunWithinTimeout(controller.ConnectAsync("server.example.com", cts.Token));

    Assert.False(connected);
    Assert.Equal(AssistSessionState.Disconnected, controller.State);
    Assert.Equal(Localization.StatusConnectCancelled, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_OneTenantOffered_CreatesTheSessionInItWithoutAsking()
  {
    var hub = new FakeHubClient();
    var settings = new FakeSettingsService();
    var controller = CreateController(hub, new FakeTenantListService(), settings);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));

    // One tenant to pick is not a question worth asking, so the connect never parks on a choice.
    Assert.False(controller.RequiresTenantChoice);
    Assert.Equal(FakeTenantListService.DefaultTenantId, hub.LastCreateTenantId);
    Assert.Equal(FakeTenantListService.DefaultTenantId, controller.SelectedTenantId);
    Assert.Equal(FakeTenantListService.DefaultTenantId, settings.SavedTenantId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_SavedTenantNoLongerOffered_AsksForAChoiceAndCreatesNothing()
  {
    var acme = Guid.NewGuid();
    var globex = Guid.NewGuid();
    var initech = Guid.NewGuid();
    var settings = new FakeSettingsService();
    var hub = new FakeHubClient();
    var controller = CreateController(
      hub,
      new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(globex, "Globex")] },
      settings);

    Assert.False(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    Assert.True(await RunWithinTimeout(controller.ChooseTenantAsync(globex, CancellationToken.None)));
    await RunWithinTimeout(controller.DisposeAsync());
    Assert.Equal(globex, settings.SavedTenantId);

    // The server stopped offering the tenant that was chosen. Sending the saved id anyway would open
    // a session no technician of that tenant can resolve, wasting the customer's waiting window.
    var reconnectHub = new FakeHubClient();
    var reconnect = CreateController(
      reconnectHub,
      new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(initech, "Initech")] },
      settings);

    var connected = await RunWithinTimeout(reconnect.ConnectAsync("server.example.com", CancellationToken.None));

    Assert.False(connected);
    Assert.True(reconnect.RequiresTenantChoice);
    Assert.Null(reconnect.SelectedTenantId);
    Assert.Equal(0, reconnectHub.CreateSessionCallCount);
    await RunWithinTimeout(reconnect.DisposeAsync());
  }

  [Fact]
  public async Task Connect_SavedTenantStillOffered_CreatesTheSessionWithoutAsking()
  {
    var acme = Guid.NewGuid();
    var globex = Guid.NewGuid();
    var settings = new FakeSettingsService();
    var controller = CreateController(
      hub: new FakeHubClient(),
      tenants: new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(globex, "Globex")] },
      settings: settings);

    Assert.False(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    Assert.True(await RunWithinTimeout(controller.ChooseTenantAsync(globex, CancellationToken.None)));
    await RunWithinTimeout(controller.DisposeAsync());

    // A second controller over the same saved settings is the app restarting against the same
    // server. The tenant it stored has to come back off the settings, or every connect re-asks.
    var reconnectHub = new FakeHubClient();
    var reconnect = CreateController(
      reconnectHub,
      new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(globex, "Globex")] },
      settings);

    Assert.True(await RunWithinTimeout(reconnect.ConnectAsync("server.example.com", CancellationToken.None)));

    Assert.False(reconnect.RequiresTenantChoice);
    Assert.Equal(globex, reconnectHub.LastCreateTenantId);
    await RunWithinTimeout(reconnect.DisposeAsync());
  }

  [Fact]
  public async Task Connect_ServerBaseAccepted_ConnectsToTheAssistHubPath()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));

    // The typed client treats this Uri as the hub address as-is, so a missing path sends the
    // negotiation to the server root.
    Assert.Equal(new Uri("https://server.example.com/hubs/assist"), hub.LastHubEndpoint);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_TenantListEmpty_EndsWithAStatusAndNoSession()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub, new FakeTenantListService { OfferedTenants = [] });

    var connected = await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None));

    Assert.False(connected);
    Assert.Equal(Localization.StatusNoTenantsOffered, controller.StatusMessage);
    Assert.Equal(AssistSessionState.Disconnected, controller.State);
    Assert.Equal(0, hub.CreateSessionCallCount);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_TenantListUnavailable_EndsWithAStatusAndNoSession()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub, new FakeTenantListService { IsUnavailable = true });

    var connected = await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None));

    // The offer names the tenant a session is created in, so a server that will not answer for it
    // has nothing to connect to. The shape matches an unreachable server: a message, no session.
    Assert.False(connected);
    Assert.Equal(Localization.StatusTenantListUnavailable, controller.StatusMessage);
    Assert.Equal(AssistSessionState.Disconnected, controller.State);
    Assert.Equal(0, hub.CreateSessionCallCount);
    Assert.Null(hub.LastHubEndpoint);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task Connect_TwoTenantsAndNoSavedChoice_StopsBeforeConnectingAndAsksForOne()
  {
    var acme = Guid.NewGuid();
    var globex = Guid.NewGuid();
    var hub = new FakeHubClient();
    var settings = new FakeSettingsService();
    var controller = CreateController(
      hub,
      new FakeTenantListService { OfferedTenants = [new(acme, "Acme"), new(globex, "Globex")] },
      settings);

    var connected = await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None));

    Assert.False(connected);
    Assert.True(controller.RequiresTenantChoice);
    Assert.Null(controller.SelectedTenantId);
    Assert.Equal(2, controller.TenantOptions.Count);
    Assert.Equal(0, hub.CreateSessionCallCount);

    // Nothing connected yet, so a connect the customer still has to answer costs them nothing.
    Assert.Null(hub.LastHubEndpoint);
    Assert.Null(settings.SavedTenantId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public void DisplayText_NameBlankOrMissing_ShowsTheTenantId()
  {
    var tenantId = Guid.NewGuid();

    // The server is not required to name a tenant, and an empty picker entry is worse than an
    // unfriendly one.
    Assert.Equal(tenantId.ToString(), new AssistTenantOption(tenantId, null).DisplayText);
    Assert.Equal(tenantId.ToString(), new AssistTenantOption(tenantId, "   ").DisplayText);
  }

  [Fact]
  public void DisplayText_NamePresent_ShowsTheName()
  {
    Assert.Equal("Acme", new AssistTenantOption(Guid.NewGuid(), "Acme").DisplayText);
  }

  [Fact]
  public async Task EndSession_ReentrantServerNotification_CompletesWithoutDeadlock()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    hub.OnEndSession = sessionId =>
      controller.HandleSessionEnded(new(sessionId, AssistSessionEndedReason.EndedByPeer));

    await ActivateSessionAsync(controller, hub, Guid.NewGuid());

    await RunWithinTimeout(controller.EndSessionAsync());

    Assert.Equal(AssistSessionState.Ready, controller.State);
    Assert.False(string.IsNullOrEmpty(controller.Code));
    Assert.True(hub.EndSessionCallCount >= 1);
    Assert.True(hub.CreateSessionCallCount >= 2);

    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentCancelled_MatchingPendingSession_ClearsConsentAndGoesReady()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var viewerId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, viewerId)));
    await WaitForStateAsync(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentCancelled(new(sessionId, viewerId)));
    await WaitForStateAsync(controller, AssistSessionState.Ready);
    Assert.Null(controller.PendingSessionId);
    Assert.Equal(Localization.StatusConsentCancelled, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentCancelled_StaleSession_IsIgnored()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(hub.LastSessionId, Guid.NewGuid())));
    await WaitForStateAsync(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentCancelled(new(Guid.NewGuid(), Guid.NewGuid())));

    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentRequested_SecondJoiner_QueuesBehindTheFirstPrompt()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();

    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, firstId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));
    await WaitForAsync(() => controller.PendingConsentCount == 2);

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

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var viewerId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, viewerId)));
    await WaitForStateAsync(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.HandleConsentTimedOut(new(sessionId, viewerId)));
    await WaitForStateAsync(controller, AssistSessionState.Ready);
    Assert.Null(controller.PendingSessionId);
    Assert.Equal(Localization.StatusConsentTimedOut, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleConsentTimedOut_StaleSession_IsIgnored()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(hub.LastSessionId, Guid.NewGuid())));
    await WaitForStateAsync(controller, AssistSessionState.PendingConsent);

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

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    await ActivateSessionAsync(controller, hub, Guid.NewGuid());
    await WaitForStateAsync(controller, AssistSessionState.Active);

    await RunWithinTimeout(controller.HandleSessionEnded(new(hub.LastSessionId, reason)));
    await WaitForStateAsync(controller, AssistSessionState.Ready);

    Assert.Equal(expectedMessage, controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleSessionStarted_HostFailsForOneJoiner_KeepsTheOtherViewerAndTheCode()
  {
    var hub = new FakeHubClient();
    var failingId = Guid.NewGuid();
    var controller = CreateController(hub, new SelectiveFailingHostFactory(failingId));

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var stayingId = Guid.NewGuid();

    await ActivateSessionAsync(controller, hub, stayingId);
    await WaitForAsync(() => controller.ActiveViewers.Count == 1);

    // A second joiner is approved, but its responder host fails to start. That must retire only this
    // joiner, not take the working viewer down or mint a fresh code.
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(sessionId, failingId, "token", "Raj", "raj@example.com")));

    // The start push only posts to the work queue, and it sets Active before the host start fails.
    // Drain the queue with a benign removal so the assertions see the settled state, not that transient.
    await RunWithinTimeout(controller.RemoveViewerAsync(Guid.NewGuid()));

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

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));

    await RunWithinTimeout(controller.HandleSessionStarted(
      new(hub.LastSessionId, Guid.NewGuid(), "token", string.Empty, "tech@example.com")));
    await WaitForStateAsync(controller, AssistSessionState.Active);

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

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();

    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, firstId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));
    await RunWithinTimeout(controller.RespondToConsentAsync(approved: true));

    // The approved joiner's start push arrives while the second is still queued. Dropping to Active
    // here would hide the promoted prompt and leave the second joiner invisible until it times out.
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(sessionId, firstId, "token", "Jane", "jane@example.com")));
    await WaitForAsync(() => controller.ActiveViewers.Count == 1);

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

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var workingId = Guid.NewGuid();
    var retiredId = Guid.NewGuid();

    await ActivateSessionAsync(controller, hub, workingId);
    await WaitForAsync(() => controller.ActiveViewers.Count == 1);

    // A second joiner is approved, then drops before its start push is processed. The server retires
    // it as viewer-ended because it was already active, while the first viewer keeps its responder.
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, retiredId, "Raj")));
    await RunWithinTimeout(controller.RespondToConsentAsync(approved: true));
    await RunWithinTimeout(controller.HandleViewerEndedAsync(
      new(sessionId, retiredId, AssistSessionEndedReason.PeerDisconnected)));
    await WaitForAsync(() => controller.PendingConsentCount == 0);

    // The modal must not strand over a live session with no joiner behind it.
    Assert.Equal(AssistSessionState.Active, controller.State);
    Assert.Null(controller.PendingConsentViewerId);
    Assert.Equal([workingId], controller.ActiveViewers.Select(x => x.ViewerId).ToList());
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleViewerEnded_LastViewer_ReportsTheEndReasonOnTheIdleScreen()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var viewerId = Guid.NewGuid();
    await ActivateSessionAsync(controller, hub, viewerId);
    await WaitForStateAsync(controller, AssistSessionState.Active);

    await RunWithinTimeout(controller.HandleViewerEndedAsync(
      new(hub.LastSessionId, viewerId, AssistSessionEndedReason.PeerDisconnected)));
    await WaitForStateAsync(controller, AssistSessionState.Ready);

    // The idle screen must acknowledge the removal rather than still read "Connected to Jane."
    Assert.Equal("The technician disconnected.", controller.StatusMessage);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task HandleViewerEnded_LeavesTheOtherViewersSessionRunning()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();
    await ActivateSessionAsync(controller, hub, firstId);
    await ActivateSessionAsync(controller, hub, secondId, email: "raj@example.com");
    await WaitForAsync(() => controller.ActiveViewers.Count == 2);

    await RunWithinTimeout(controller.HandleViewerEndedAsync(
      new(sessionId, firstId, AssistSessionEndedReason.EndedByPeer)));
    await WaitForAsync(() => controller.ActiveViewers.Count == 1);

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

    var connected = await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None));

    Assert.False(connected);
    Assert.Equal(AssistSessionState.Disconnected, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RemoveViewer_CallsTheHubForThatViewerAlone()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    await ActivateSessionAsync(controller, hub, Guid.NewGuid());
    var removeMe = Guid.NewGuid();
    await ActivateSessionAsync(controller, hub, removeMe, email: "raj@example.com");
    await WaitForAsync(() => controller.ActiveViewers.Count == 2);

    await RunWithinTimeout(controller.RemoveViewerAsync(removeMe));

    Assert.Equal(1, hub.RemoveViewerCallCount);
    Assert.Equal(removeMe, hub.LastRemovedViewerId);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RespondToConsent_DecliningTheFrontPrompt_PromotesTheNextJoiner()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var sessionId = hub.LastSessionId;
    var firstId = Guid.NewGuid();
    var secondId = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, firstId, "Jane")));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(sessionId, secondId, "Raj")));

    await RunWithinTimeout(controller.RespondToConsentAsync(approved: false));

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

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    var nonce = Guid.NewGuid();
    await RunWithinTimeout(controller.HandleConsentRequested(
      ConsentRequest(hub.LastSessionId, Guid.NewGuid(), nonce: nonce)));
    await WaitForStateAsync(controller, AssistSessionState.PendingConsent);

    await RunWithinTimeout(controller.RespondToConsentAsync(true));

    Assert.Equal(nonce, hub.LastConsentNonce);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  [Fact]
  public async Task RespondToConsent_SecondQueuedResponse_IsIgnored()
  {
    var hub = new FakeHubClient();
    var controller = CreateController(hub);

    Assert.True(await RunWithinTimeout(controller.ConnectAsync("server.example.com", CancellationToken.None)));
    await RunWithinTimeout(controller.HandleConsentRequested(ConsentRequest(hub.LastSessionId, Guid.NewGuid())));
    await WaitForStateAsync(controller, AssistSessionState.PendingConsent);

    // Queue accept and decline back-to-back without awaiting, as double-clicking the consent
    // modal does. Only the first response may reach the server. A queued decline that lands
    // after the server already activated the session would tear the new session down.
    var accept = controller.RespondToConsentAsync(true);
    var decline = controller.RespondToConsentAsync(false);
    await RunWithinTimeout(accept);
    await RunWithinTimeout(decline);

    Assert.Equal(1, hub.ConsentResponseCallCount);
    Assert.True(hub.LastConsentApproved);
    Assert.Equal(AssistSessionState.PendingConsent, controller.State);
    await RunWithinTimeout(controller.DisposeAsync());
  }

  private static async Task ActivateSessionAsync(
    AssistSessionCoordinator controller,
    FakeHubClient hub,
    Guid viewerId,
    string? email = "jane@example.com")
  {
    await RunWithinTimeout(controller.HandleSessionStarted(
      new(hub.LastSessionId, viewerId, "token", "Jane", email)));

    await WaitForStateAsync(controller, AssistSessionState.Active);
  }

  private static AssistConsentRequestedDto ConsentRequest(
    Guid sessionId,
    Guid viewerId,
    string name = "Jane",
    string? email = null,
    Guid? nonce = null) =>
    new(sessionId, viewerId, name, email, nonce ?? Guid.NewGuid());

  private static AssistSessionCoordinator CreateController(FakeHubClient hub) =>
    CreateController(hub, new FakeTenantListService(), new FakeSettingsService());

  private static AssistSessionCoordinator CreateController(FakeHubClient hub, IAssistSessionHostFactory hostFactory) =>
    new(
      hub,
      hostFactory,
      new FakeSettingsService(),
      new FakeTenantListService(),
      NullLogger<AssistSessionCoordinator>.Instance);

  private static AssistSessionCoordinator CreateController(
    FakeHubClient hub,
    FakeTenantListService tenants) =>
    CreateController(hub, tenants, new FakeSettingsService());

  private static AssistSessionCoordinator CreateController(
    FakeHubClient hub,
    FakeTenantListService tenants,
    FakeSettingsService settings) =>
    new(
      hub,
      new FakeHostFactory(),
      settings,
      tenants,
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
  private static async Task WaitForAsync(Func<bool> condition)
  {
    var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
    while (!condition() && DateTime.UtcNow < deadline)
    {
      await Task.Delay(25);
    }

    Assert.True(condition());
  }

  private static async Task WaitForStateAsync(AssistSessionCoordinator controller, AssistSessionState expected)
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
    public Guid LastCreateTenantId { get; private set; }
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

    public async Task<HubResult<CreateAssistSessionResponseDto>> CreateAssistSession(
      CreateAssistSessionRequestDto request)
    {
      CreateSessionCallCount++;
      LastCreateTenantId = request.TenantId;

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
      return Task.FromResult(HubResult.Ok());
    }

    public Task Send(string methodName, object?[] args, CancellationToken cancellationToken = default) =>
      Task.CompletedTask;

    public Task WaitForConnected(CancellationToken cancellationToken) => Task.CompletedTask;
  }

  /// <summary>
  /// Holds the settings between reads the way the saved file does, so a reconnect can be shown to
  /// come back with the tenant the previous connect stored. Each read hands out a copy, matching the
  /// real service, which deserializes a fresh object every time.
  /// </summary>
  private sealed class FakeSettingsService : IAssistSettingsService
  {
    private AssistAppSettings _settings = new();

    public Guid? SavedTenantId => _settings.TenantId;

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
        TenantId = source.TenantId,
        Theme = source.Theme
      };
  }

  /// <summary>
  /// Stands in for the tenant list the server publishes before a session exists. One tenant is
  /// offered by default, which is the shape that keeps a connect prompt-free, so the tests that only
  /// need a connected controller never have to name a tenant.
  /// </summary>
  private sealed class FakeTenantListService : IAssistTenantListService
  {
    public static readonly Guid DefaultTenantId = Guid.Parse("2c7f4a1e-8b3d-4f0a-9c6e-5d21b7a3e944");

    /// <summary>
    /// Answers the way an unreachable server or a failed response does, which the coordinator reports
    /// differently from a server that offers nothing.
    /// </summary>
    public bool IsUnavailable { get; init; }

    public IReadOnlyList<PublicTenantDto> OfferedTenants { get; init; } = [new(DefaultTenantId, "Acme")];

    public Task<Result<IReadOnlyList<PublicTenantDto>>> GetTenantsAsync(
      Uri serverUri,
      CancellationToken cancellationToken) =>
      Task.FromResult(IsUnavailable
        ? Result.Fail<IReadOnlyList<PublicTenantDto>>("The server could not be reached.")
        : Result.Ok(OfferedTenants));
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
