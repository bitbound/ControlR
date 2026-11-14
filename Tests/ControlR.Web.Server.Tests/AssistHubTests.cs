using System.Reflection;
using System.Security.Claims;
using System.Threading.RateLimiting;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Services.Assist;
using ControlR.Web.Server.Services.Authorization;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Web.Server.Tests;

public class AssistHubTests(ITestOutputHelper testOutput)
{
  /// <summary>
  /// Every rejection on the join path answers with this one string, so a reusable code never confirms
  /// that it exists.
  /// </summary>
  private const string JoinRejectedMessage = "The code is invalid or no longer active.";

  /// <summary>
  /// The tenant an anonymous assist connection creates its session in. A test that drives the
  /// technician side creates the session in that technician's own tenant instead.
  /// </summary>
  private static readonly Guid _assistTenantId = Guid.Parse("6f1c2a34-90d7-4b6e-9b41-3a5c8e7d2f10");

  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task CancelAssistConsent_ByViewerConnectionWhilePending_DropsThatViewerAndNotifiesAssist()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-1");

    var result = await hub.CancelAssistConsent(new(session.SessionId, viewer.ViewerId, viewer.ConsentNonce!.Value));

    Assert.True(result.IsSuccess);
    Assert.Empty((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Assist.Verify(
      c => c.AssistConsentCancelled(It.Is<AssistConsentCancelledDto>(dto =>
        dto.SessionId == session.SessionId && dto.ViewerId == viewer.ViewerId)),
      Times.Once);
    clients.Viewer.Verify(
      c => c.AssistConsentCancelled(It.IsAny<AssistConsentCancelledDto>()),
      Times.Never);
  }

  [Fact]
  public async Task CancelAssistConsent_ByWrongConnection_ReturnsUnauthorizedAndLeavesViewerPending()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "someone-else");

    var result = await hub.CancelAssistConsent(new(session.SessionId, viewer.ViewerId, viewer.ConsentNonce!.Value));

    Assert.False(result.IsSuccess);
    Assert.Equal("Unauthorized.", result.Reason);
    Assert.Single((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Assist.Verify(
      c => c.AssistConsentCancelled(It.IsAny<AssistConsentCancelledDto>()),
      Times.Never);
  }

  /// <summary>
  /// A tenant B technician whose connection and user id match the ownership fields the hub checks
  /// still cannot cancel consent on a tenant A session. Only the tenant filter on the lookup can stop
  /// this call, and the hub answers a cross-tenant attempt the same way it answers an unknown session
  /// id, so the attempt carries no existence oracle.
  /// </summary>
  [Fact]
  public async Task CancelAssistConsent_TechnicianFromAnotherTenant_ReturnsOkAndLeavesViewerInPlace()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenantA = await testApp.Services.CreateTestTenant("Tenant A");
    var tenantB = await testApp.Services.CreateTestTenant("Tenant B");
    var techB = await testApp.Services.CreateTestUser(tenantB.Id, email: "tech-b@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenantA.Id, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(
      cache,
      session,
      tenantA.Id,
      "tech-b-conn",
      techB.Id,
      displayName: "Tech B",
      email: "tech-b@example.com");
    var (hub, clients) = await CreateHubAsync(testApp, techB, tenantB.Id, connectionId: "tech-b-conn");

    var result = await hub.CancelAssistConsent(new(session.SessionId, viewer.ViewerId, viewer.ConsentNonce!.Value));

    Assert.True(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal(AssistViewerStatus.PendingConsent, stored.Viewers.Single().Status);
    Assert.Equal("tech-b-conn", stored.Viewers.Single().ConnectionId);
    Assert.Equal(techB.Id.ToString(), stored.Viewers.Single().UserId);
    Assert.Equal(tenantA.Id, stored.TenantId);
    clients.Assist.Verify(
      c => c.AssistConsentCancelled(It.IsAny<AssistConsentCancelledDto>()),
      Times.Never);
  }

  /// <summary>
  /// A technician who already got in cannot use the cancel button to reopen the prompt, which is the
  /// path that would otherwise hand them a fresh consent round on a session already running.
  /// </summary>
  [Fact]
  public async Task CancelAssistConsent_WhenViewerAlreadyActive_ReturnsOkAndLeavesViewerActive()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, viewer.ViewerId, viewer.ConsentNonce!.Value, ct);
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-1");

    var result = await hub.CancelAssistConsent(new(session.SessionId, viewer.ViewerId, Guid.Empty));

    Assert.True(result.IsSuccess);
    Assert.Equal(AssistViewerStatus.Active, (await GetSessionAsync(cache, session.SessionId)).Viewers.Single().Status);
    clients.Assist.Verify(
      c => c.AssistConsentCancelled(It.IsAny<AssistConsentCancelledDto>()),
      Times.Never);
  }

  [Fact]
  public async Task CancelAssistConsent_WithUnknownViewerId_ReturnsOkAndNotifiesNobody()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    _ = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-1");

    var result = await hub.CancelAssistConsent(new(session.SessionId, Guid.NewGuid(), Guid.NewGuid()));

    Assert.True(result.IsSuccess);
    Assert.Single((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Assist.Verify(
      c => c.AssistConsentCancelled(It.IsAny<AssistConsentCancelledDto>()),
      Times.Never);
  }

  [Fact]
  public async Task CreateAssistSession_NewConnection_ReturnsCodeAndSessionId()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var (hub, _) = await CreateHubAsync(testApp, user: null);

    var result = await hub.CreateAssistSession(new CreateAssistSessionRequestDto(_assistTenantId));

    Assert.True(result.IsSuccess);
    Assert.Equal(AssistSessionCache.CodeLength, result.Value!.Code.Length);
    Assert.NotEqual(Guid.Empty, result.Value.SessionId);
  }

  [Fact]
  public async Task CreateAssistSession_OverThePerHostLimit_IsRejected()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);

    // One permit per partition, so the second create on the same key has to be refused. The limiter
    // the app registers is far wider, and this test only needs to prove the hub honors a refusal.
    var limiter = PartitionedRateLimiter.Create<HubCallerContext, string>(
      _ => RateLimitPartition.GetFixedWindowLimiter(
        "same-host",
        _ => new FixedWindowRateLimiterOptions
        {
          PermitLimit = 1,
          Window = TimeSpan.FromMinutes(1),
          QueueLimit = 0,
          AutoReplenishment = false
        }));

    var (hub, _) = await CreateHubAsync(
      testApp,
      user: null,
      connectionId: "assist-conn-1",
      sessionCreateLimiter: limiter);

    Assert.True((await hub.CreateAssistSession(new CreateAssistSessionRequestDto(_assistTenantId))).IsSuccess);

    var rejected = await hub.CreateAssistSession(new CreateAssistSessionRequestDto(_assistTenantId));

    Assert.False(rejected.IsSuccess);
    Assert.Null(rejected.Value);
  }

  [Fact]
  public async Task EndAssistSession_ByAssistConnection_RemovesSessionAndNotifiesEveryViewer()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var first = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, first.ViewerId, first.ConsentNonce!.Value, ct);
    var second = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, second.ViewerId, second.ConsentNonce!.Value, ct);
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.EndAssistSession(new(session.SessionId));

    // Ending is the anti-scam control, so it clears the whole session rather than the one pairing the
    // customer happened to look at.
    Assert.True(result.IsSuccess);
    Assert.Null(await cache.TryGetAsync(session.SessionId, tenantId: null, ct));
    clients.Viewer.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.EndedByPeer)),
      Times.Once);
    clients.Viewer2.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.EndedByPeer)),
      Times.Once);
  }

  [Fact]
  public async Task EndAssistSession_ByUnrelatedConnection_ReturnsUnauthorized()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var (hub, _) = await CreateHubAsync(testApp, user: null, connectionId: "unrelated");

    var result = await hub.EndAssistSession(new(session.SessionId));

    Assert.False(result.IsSuccess);
    Assert.Equal("Unauthorized.", result.Reason);
    Assert.NotNull(await cache.TryGetAsync(session.SessionId, tenantId: null, ct));
  }

  /// <summary>
  /// Ending is the customer's everyone-out control. With several technicians on one code, a viewer
  /// being able to call it would make one technician's exit everyone else's teardown, so the only
  /// thing a technician may take down is their own pairing.
  /// </summary>
  [Fact]
  public async Task EndAssistSession_ByViewerConnection_ReturnsUnauthorizedAndKeepsEveryViewer()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var first = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, first.ViewerId, first.ConsentNonce!.Value, ct);
    var second = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, second.ViewerId, second.ConsentNonce!.Value, ct);
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-1");

    var result = await hub.EndAssistSession(new(session.SessionId));

    Assert.False(result.IsSuccess);
    Assert.Equal("Unauthorized.", result.Reason);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal(2, stored.Viewers.Count);
    Assert.Equal(AssistSessionStatus.Active, stored.Status);
    clients.Viewer.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    clients.Viewer2.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
  }

  /// <summary>
  /// A tenant B technician who holds both ownership fields the hub checks, a viewer connection and a
  /// viewer user id, still cannot end a tenant A session. Without the tenant filter on the lookup the
  /// participant check below the lookup would pass and the session would be deleted.
  /// </summary>
  [Fact]
  public async Task EndAssistSession_TechnicianFromAnotherTenant_ReturnsOkAndLeavesSessionIntact()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenantA = await testApp.Services.CreateTestTenant("Tenant A");
    var tenantB = await testApp.Services.CreateTestTenant("Tenant B");
    var techB = await testApp.Services.CreateTestUser(tenantB.Id, email: "tech-b@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenantA.Id, "assist-conn-1", ct);
    _ = await BeginConsentAsync(
      cache,
      session,
      tenantA.Id,
      "tech-b-conn",
      techB.Id,
      displayName: "Tech B",
      email: "tech-b@example.com");
    var (hub, clients) = await CreateHubAsync(testApp, techB, tenantB.Id, connectionId: "tech-b-conn");

    var result = await hub.EndAssistSession(new(session.SessionId));

    // A session the caller cannot see reads the same as one that never existed, so the reply is the
    // no-op Ok rather than a distinct refusal that would confirm the session belongs to someone.
    Assert.True(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Single(stored.Viewers);
    Assert.Equal("tech-b-conn", stored.Viewers.Single().ConnectionId);
    Assert.Equal(tenantA.Id, stored.TenantId);
    clients.Assist.Verify(
      c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task EndAssistSession_ViewerJoinedAfterFetch_NotifiesTheLateJoiner()
  {
    var sessionId = Guid.NewGuid();
    var fetched = new AssistSession(
      sessionId,
      _assistTenantId,
      "123456789",
      "assist-conn-1",
      AssistSessionStatus.Active,
      DateTimeOffset.UtcNow,
      DateTimeOffset.UtcNow,
      [MakeViewer("viewer-conn-1")]);
    var removed = fetched with { Viewers = [.. fetched.Viewers, MakeViewer("viewer-conn-2")] };

    var cache = new Mock<IAssistSessionCache>();
    _ = cache.Setup(c => c.TryGetAsync(sessionId, null, It.IsAny<CancellationToken>())).ReturnsAsync(fetched);
    _ = cache.Setup(c => c.RemoveAsync(sessionId, It.IsAny<CancellationToken>())).ReturnsAsync(removed);
    var (hub, clients) = CreateHubWithCache(cache.Object, "assist-conn-1");

    var result = await hub.EndAssistSession(new(sessionId));

    Assert.True(result.IsSuccess);
    // The joiner that arrived between the fetch and the removal is only in the removed session, and
    // this notice is the only thing that closes its relay pair.
    clients.Viewer2.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto => dto.SessionId == sessionId)),
      Times.Once);
  }

  /// <summary>
  /// A tenant B technician holding the Flash Assist permission cannot join a code minted in tenant A.
  /// The permission check passes, so only the tenant filter on the code lookup refuses the join, and
  /// the tenant A session keeps whoever it already holds.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_CodeMintedInAnotherTenant_ReturnsInvalidCodeAndLeavesViewersAlone()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenantA = await testApp.Services.CreateTestTenant("Tenant A");
    var tenantB = await testApp.Services.CreateTestTenant("Tenant B");
    var techB = await testApp.Services.CreateTestUser(tenantB.Id, email: "tech-b@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenantA.Id, "assist-conn-1", ct);
    var alreadyIn = await BeginConsentAsync(cache, session, tenantA.Id, "viewer-conn-1");
    await GrantAssistConnectAsync(testApp, techB, tenantB.Id);
    var (hub, clients) = await CreateHubAsync(testApp, techB, tenantB.Id, connectionId: "tech-b-conn");

    var result = await hub.JoinAssistSession(new(session.Code));

    Assert.False(result.IsSuccess);
    Assert.Equal(JoinRejectedMessage, result.Reason);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal([alreadyIn.ViewerId], stored.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(tenantA.Id, stored.TenantId);
    clients.Assist.Verify(
      c => c.AssistConsentRequested(It.IsAny<AssistConsentRequestedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task JoinAssistSession_InvalidCodeFails_ReturnsFailure()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    _ = await cache.CreateAsync(tenant.Id, "assist-conn-1", TestContext.Current.CancellationToken);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, _) = await CreateHubAsync(testApp, user, tenant.Id);

    var result = await hub.JoinAssistSession(new("123456789"));

    Assert.False(result.IsSuccess);
    Assert.Equal(JoinRejectedMessage, result.Reason);
  }

  /// <summary>
  /// A code that is live but will not take this caller answers the same way an unknown code does.
  /// Anything finer, "that code is full" or "you are already in there", turns a nine digit code into
  /// an existence oracle.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_SameUserAlreadyInThatSession_ReturnsTheSameRejectionAsAnUnknownCode()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, clients) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");

    Assert.True((await hub.JoinAssistSession(new(session.Code))).IsSuccess);
    var secondAttempt = await hub.JoinAssistSession(new(session.Code));

    Assert.False(secondAttempt.IsSuccess);
    Assert.Equal(JoinRejectedMessage, secondAttempt.Reason);
    Assert.Single((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Assist.Verify(
      c => c.AssistConsentRequested(It.IsAny<AssistConsentRequestedDto>()),
      Times.Once);
  }

  /// <summary>
  /// The center of the change. Two technicians join one code, each gets a viewer row of its own with
  /// its own relay credentials and its own consent nonce, and the customer is asked about both.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_SecondTechnician_JoinsAlongsideTheFirst()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var firstTech = await testApp.Services.CreateTestUser(tenant.Id, email: "first@example.com");
    var secondTech = await testApp.Services.CreateTestUser(tenant.Id, email: "second@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, firstTech, tenant.Id);
    await GrantAssistConnectAsync(testApp, secondTech, tenant.Id);
    var (firstHub, firstClients) = await CreateHubAsync(testApp, firstTech, tenant.Id, connectionId: "viewer-conn-1");
    var (secondHub, secondClients) = await CreateHubAsync(testApp, secondTech, tenant.Id, connectionId: "viewer-conn-2");

    var first = await firstHub.JoinAssistSession(new(session.Code));
    var second = await secondHub.JoinAssistSession(new(session.Code));

    Assert.True(first.IsSuccess);
    Assert.True(second.IsSuccess);
    Assert.NotEqual(first.Value!.ViewerId, second.Value.ViewerId);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal(2, stored.Viewers.Count);
    Assert.All(stored.Viewers, viewer => Assert.Equal(AssistViewerStatus.PendingConsent, viewer.Status));
    Assert.Equal(2, stored.Viewers.Select(x => x.AccessToken).Distinct().Count());
    firstClients.Assist.Verify(
      c => c.AssistConsentRequested(It.Is<AssistConsentRequestedDto>(dto => dto.ViewerId == first.Value!.ViewerId)),
      Times.Once);
    secondClients.Assist.Verify(
      c => c.AssistConsentRequested(It.Is<AssistConsentRequestedDto>(dto => dto.ViewerId == second.Value!.ViewerId)),
      Times.Once);
  }

  /// <summary>
  /// A user principal carrying no tenant claim cannot join a valid code. Two layers enforce this,
  /// ClaimsPrincipalExtensions rejecting the descriptor and the permission evaluator having no
  /// tenant to resolve the grant against, so the join fails whichever of them is changed.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_TenantlessUserPrincipal_CannotJoinValidCode()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, _) = await CreateHubAsync(testApp, user, tenant.Id, withTenantClaim: false);

    var result = await hub.JoinAssistSession(new(session.Code));

    Assert.False(result.IsSuccess);
    Assert.Empty((await GetSessionAsync(cache, session.SessionId)).Viewers);
  }

  [Fact]
  public async Task JoinAssistSession_TooManyInvalidCodes_RefusesFurtherAttempts()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", TestContext.Current.CancellationToken);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, _) = await CreateHubAsync(testApp, user, tenant.Id);

    HubResult<JoinAssistSessionResponseDto> lastResult = HubResult.Ok<JoinAssistSessionResponseDto>(
      new(Guid.Empty, Guid.Empty, Guid.Empty));
    for (var i = 0; i < 11; i++)
    {
      lastResult = await hub.JoinAssistSession(new("123456789"));
    }

    Assert.False(lastResult.IsSuccess);
    Assert.Contains("Too many invalid codes", lastResult.Reason);

    // Even the real code is refused once the limit is hit.
    var withRealCode = await hub.JoinAssistSession(new(session.Code));
    Assert.False(withRealCode.IsSuccess);
  }

  [Fact]
  public async Task JoinAssistSession_UnauthenticatedUser_ReturnsUnauthorized()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    _ = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var (hub, _) = await CreateHubAsync(testApp, user: null);
    var session = await cache.TryGetByAssistConnectionIdAsync("assist-conn-1", ct);

    var result = await hub.JoinAssistSession(new(session!.Code));

    Assert.False(result.IsSuccess);
    Assert.Equal("Unauthorized.", result.Reason);
  }

  /// <summary>
  /// The whole point of the per-user attempt tracker. A technician who exhausts the invalid-code
  /// budget on one connection must not get it back by reconnecting, so even the real code is
  /// refused on a fresh connection.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_ValidCodeAfterExhaustedAttemptsFromAPriorConnection_IsRefused()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);

    var (firstHub, _) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");
    for (var i = 0; i < 10; i++)
    {
      Assert.False((await firstHub.JoinAssistSession(new("123456789"))).IsSuccess);
    }

    var (reconnectedHub, _) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-2");
    var result = await reconnectedHub.JoinAssistSession(new(session.Code));

    Assert.False(result.IsSuccess);
    Assert.Contains("Too many invalid codes", result.Reason);
    Assert.Empty((await GetSessionAsync(cache, session.SessionId)).Viewers);
  }

  /// <summary>
  /// A code is reusable and several technicians join with one, so joining is no longer proof that the
  /// caller was legitimate. If a code merely resolving refreshed the budget, anyone holding one known
  /// valid code could re-arm the counter forever and guess indefinitely. Only the customer approving
  /// the join refreshes it, which
  /// <see cref="RespondToAssistConsent_Approved_ResetsTheAttemptBudget"/> pins.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_ValidCodeJoin_LeavesTheAttemptBudgetSpent()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, _) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");

    for (var i = 0; i < 9; i++)
    {
      Assert.False((await hub.JoinAssistSession(new("123456789"))).IsSuccess);
    }

    // One join short of the cap, and the code itself does not spend or refund anything.
    Assert.True((await hub.JoinAssistSession(new(session.Code))).IsSuccess);
    Assert.Equal(JoinRejectedMessage, (await hub.JoinAssistSession(new("123456789"))).Reason);
    Assert.Contains("Too many invalid codes", (await hub.JoinAssistSession(new("123456789"))).Reason);
  }

  /// <summary>
  /// A live code that will not take this caller spends nothing and refunds nothing. The rejection
  /// looks identical to an unknown code, so the budget is the only thing telling the two apart, and
  /// this pins that it stays exactly where the typos left it.
  /// </summary>
  [Fact]
  public async Task JoinAssistSession_ValidCodeRejectedWhileAlreadyInSession_LeavesTheAttemptBudgetUnchanged()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, _) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");

    Assert.True((await hub.JoinAssistSession(new(session.Code))).IsSuccess);
    for (var i = 0; i < 9; i++)
    {
      Assert.False((await hub.JoinAssistSession(new("123456789"))).IsSuccess);
    }

    // The code is live, but this technician already holds a viewer row, so the join is refused
    // without touching the budget.
    Assert.Equal(JoinRejectedMessage, (await hub.JoinAssistSession(new(session.Code))).Reason);

    // The tenth typo still answers "invalid code" and only the eleventh is refused outright. A
    // reset on the refused join would push that refusal past the eleventh, and a spent attempt
    // would pull it ahead of the tenth.
    Assert.Equal(JoinRejectedMessage, (await hub.JoinAssistSession(new("123456789"))).Reason);
    Assert.Contains("Too many invalid codes", (await hub.JoinAssistSession(new("123456789"))).Reason);
  }

  [Fact]
  public async Task JoinAssistSession_ValidCode_HoldsTheViewerPendingAndNotifiesAssist()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: "tech@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, clients) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");

    var result = await hub.JoinAssistSession(new(session.Code));

    Assert.True(result.IsSuccess);
    Assert.Equal(session.SessionId, result.Value!.SessionId);
    var viewer = (await GetSessionAsync(cache, session.SessionId)).Viewers.Single();
    Assert.Equal(result.Value.ViewerId, viewer.ViewerId);
    Assert.Equal(result.Value.ConsentNonce, viewer.ConsentNonce);
    Assert.Equal(AssistViewerStatus.PendingConsent, viewer.Status);
    clients.Assist.Verify(
      c => c.AssistConsentRequested(It.Is<AssistConsentRequestedDto>(dto =>
        dto.SessionId == session.SessionId &&
        dto.ViewerId == viewer.ViewerId &&
        dto.ViewerEmail == "tech@example.com" &&
        dto.ConsentNonce == viewer.ConsentNonce)),
      Times.Once);
    clients.Viewer.Verify(
      c => c.AssistConsentRequested(It.IsAny<AssistConsentRequestedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task JoinAssistSession_WithoutADisplayNamePreference_SendsAnEmptyNameInsteadOfTheEmail()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    // Seed a decoy user so the technician isn't auto-promoted to first-user server admin.
    _ = await testApp.Services.CreateTestUser(tenant.Id, email: "seed@t.local");
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: "tech@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, clients) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");

    var result = await hub.JoinAssistSession(new(session.Code));

    Assert.True(result.IsSuccess);
    var viewer = (await GetSessionAsync(cache, session.SessionId)).Viewers.Single();
    // ControlR stores the email as the user name, so either fallback would hand the customer an
    // address where a name belongs. Empty lets the assist app substitute its own localized label.
    Assert.Equal(string.Empty, viewer.DisplayName);
    clients.Assist.Verify(
      c => c.AssistConsentRequested(It.Is<AssistConsentRequestedDto>(dto =>
        dto.ViewerId == viewer.ViewerId &&
        dto.ViewerDisplayName == string.Empty)),
      Times.Once);
  }

  [Fact]
  public async Task JoinAssistSession_WithoutAssistConnectPermission_ReturnsFailureAndLeavesSessionWaiting()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    // Seed a decoy user so the technician isn't auto-promoted to first-user server admin.
    _ = await testApp.Services.CreateTestUser(tenant.Id, email: "seed@t.local");
    var user = await testApp.Services.CreateTestUser(tenant.Id, email: "tech@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    var (hub, clients) = await CreateHubAsync(testApp, user, tenant.Id);

    var result = await hub.JoinAssistSession(new(session.Code));

    Assert.False(result.IsSuccess);
    Assert.Contains("permission", result.Reason, StringComparison.OrdinalIgnoreCase);
    Assert.Empty((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Assist.Verify(
      c => c.AssistConsentRequested(It.IsAny<AssistConsentRequestedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task OnDisconnected_AssistConnectionEnds_RemovesSessionAndNotifiesEveryViewer()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    _ = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    await hub.OnDisconnectedAsync(exception: null);

    // The customer leaving ends it for everyone, since nobody is left to approve or keep unlocked.
    Assert.Null(await cache.TryGetAsync(session.SessionId, tenantId: null, ct));
    clients.Viewer.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.PeerDisconnected)),
      Times.Once);
    clients.Viewer2.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.PeerDisconnected)),
      Times.Once);
    clients.Assist.Verify(
      c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task OnDisconnected_ViewerApprovedAfterSnapshot_DropsTheActiveRowAndNotifies()
  {
    var sessionId = Guid.NewGuid();
    var viewer = MakeViewer("viewer-conn-1", AssistViewerStatus.PendingConsent);
    var session = new AssistSession(
      sessionId,
      _assistTenantId,
      "123456789",
      "assist-conn-1",
      AssistSessionStatus.Active,
      DateTimeOffset.UtcNow,
      DateTimeOffset.UtcNow,
      [viewer]);

    var cache = new Mock<IAssistSessionCache>();
    _ = cache.Setup(c => c.RemoveByAssistConnectionIdAsync("viewer-conn-1", It.IsAny<CancellationToken>()))
      .ReturnsAsync([]);
    _ = cache.Setup(c => c.SnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync([session]);
    // The customer approved between the snapshot and the pending-only removal, so that removal refuses.
    _ = cache.Setup(c => c.TryReturnViewerToWaitingAsync(
        sessionId, null, viewer.ViewerId, viewer.ConsentNonce ?? Guid.Empty, It.IsAny<CancellationToken>()))
      .ReturnsAsync((AssistViewer?)null);
    _ = cache.Setup(c => c.TryRemoveViewerAsync(sessionId, null, viewer.ViewerId, It.IsAny<CancellationToken>()))
      .ReturnsAsync(viewer with { Status = AssistViewerStatus.Active });
    var (hub, clients) = CreateHubWithCache(cache.Object, "viewer-conn-1");

    await hub.OnDisconnectedAsync(exception: null);

    // A connection that is gone must never leave an Active viewer with live relay credentials behind.
    cache.Verify(
      c => c.TryRemoveViewerAsync(sessionId, null, viewer.ViewerId, It.IsAny<CancellationToken>()),
      Times.Once);
    clients.Assist.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto =>
        dto.SessionId == sessionId && dto.ViewerId == viewer.ViewerId)),
      Times.Once);
    clients.Assist.Verify(c => c.AssistConsentCancelled(It.IsAny<AssistConsentCancelledDto>()), Times.Never);
  }

  /// <summary>
  /// A technician walking away mid-consent is a cancel for that prompt only. The technician already
  /// working keeps the session, which is what a support call with two vendors on one machine needs.
  /// </summary>
  [Fact]
  public async Task OnDisconnected_ViewerConnectionEndsDuringConsent_DropsThatViewerAndKeepsTheSession()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var working = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, working.ViewerId, working.ConsentNonce!.Value, ct);
    _ = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-2");

    await hub.OnDisconnectedAsync(exception: null);

    var updated = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal([working.ViewerId], updated.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.Active, updated.Status);
    clients.Assist.Verify(
      c => c.AssistConsentCancelled(It.Is<AssistConsentCancelledDto>(dto => dto.SessionId == session.SessionId)),
      Times.Once);
    clients.Assist.Verify(
      c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task OnDisconnected_ViewerConnectionEndsWhileActive_DropsThatViewerAndReturnsCodeToWaiting()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, viewer.ViewerId, viewer.ConsentNonce!.Value, ct);
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-1");

    await hub.OnDisconnectedAsync(exception: null);

    // The code survives its last technician, so the customer does not have to start a new session for
    // the next call.
    var updated = await GetSessionAsync(cache, session.SessionId);
    Assert.Empty(updated.Viewers);
    Assert.Equal(AssistSessionStatus.WaitingForViewer, updated.Status);
    clients.Assist.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto =>
        dto.SessionId == session.SessionId &&
        dto.ViewerId == viewer.ViewerId &&
        dto.Reason == AssistSessionEndedReason.PeerDisconnected)),
      Times.Once);
  }

  [Fact]
  public async Task RemoveAssistViewer_ByAssistConnection_DropsThatViewerAndNotifiesBothSides()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var staying = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, staying.ViewerId, staying.ConsentNonce!.Value, ct);
    var leaving = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RemoveAssistViewer(new(session.SessionId, leaving.ViewerId));

    Assert.True(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal([staying.ViewerId], stored.Viewers.Select(x => x.ViewerId).ToList());
    clients.Viewer2.Verify(
      c => c.AssistSessionEnded(It.Is<AssistSessionEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.Reason == AssistSessionEndedReason.EndedByPeer)),
      Times.Once);
    clients.Assist.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto =>
        dto.SessionId == session.SessionId &&
        dto.ViewerId == leaving.ViewerId &&
        dto.Reason == AssistSessionEndedReason.EndedByPeer)),
      Times.Once);
  }

  /// <summary>
  /// A technician leaving on their own drops only their row. Closing the tab already does this
  /// through the disconnect handler, so the explicit call cannot be stronger: the session stays up
  /// for everyone else and the caller is not pushed their own ending.
  /// </summary>
  [Fact]
  public async Task RemoveAssistViewer_ByThatViewersConnection_DropsOnlyThatViewerAndNotifiesTheCustomer()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var staying = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, staying.ViewerId, staying.ConsentNonce!.Value, ct);
    var leaving = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, leaving.ViewerId, leaving.ConsentNonce!.Value, ct);
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-2");

    var result = await hub.RemoveAssistViewer(new(session.SessionId, leaving.ViewerId));

    Assert.True(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal([staying.ViewerId], stored.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.Active, stored.Status);
    clients.Viewer.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    clients.Viewer2.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
    clients.Assist.Verify(
      c => c.AssistViewerEnded(It.Is<AssistViewerEndedDto>(dto =>
        dto.SessionId == session.SessionId && dto.ViewerId == leaving.ViewerId)),
      Times.Once);
  }

  /// <summary>
  /// A technician may drop their own row but never a peer's. Without the connection check on the
  /// named row, one technician could clear the customer's screen of a colleague who is also
  /// watching the same machine.
  /// </summary>
  [Fact]
  public async Task RemoveAssistViewer_ByViewerConnection_ReturnsUnauthorizedAndKeepsBothViewers()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var first = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var second = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    var (hub, _) = await CreateHubAsync(testApp, user: null, connectionId: "viewer-conn-1");

    var result = await hub.RemoveAssistViewer(new(session.SessionId, second.ViewerId));

    Assert.False(result.IsSuccess);
    Assert.Equal("Unauthorized.", result.Reason);
    Assert.Equal(2, (await GetSessionAsync(cache, session.SessionId)).Viewers.Count);
  }

  [Fact]
  public async Task RemoveAssistViewer_WithUnknownViewerId_ReturnsOkAndNotifiesNobody()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    _ = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RemoveAssistViewer(new(session.SessionId, Guid.NewGuid()));

    Assert.True(result.IsSuccess);
    Assert.Single((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Assist.Verify(
      c => c.AssistViewerEnded(It.IsAny<AssistViewerEndedDto>()),
      Times.Never);
  }

  [Fact]
  public async Task RespondToAssistConsent_ApprovedForAViewerThatIsGone_FailsAndLeavesTheOthersAlone()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    _ = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(new(session.SessionId, Guid.NewGuid(), true, Guid.NewGuid()));

    Assert.False(result.IsSuccess);
    Assert.Single((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Viewer.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
  }

  [Fact]
  public async Task RespondToAssistConsent_ApprovedFromAssistConnection_ActivatesAndSendsThatViewersToken()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1", email: "jane@example.com");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(
      new(session.SessionId, viewer.ViewerId, true, viewer.ConsentNonce!.Value));

    Assert.True(result.IsSuccess);
    var activated = (await GetSessionAsync(cache, session.SessionId)).Viewers.Single();
    Assert.Equal(AssistViewerStatus.Active, activated.Status);
    clients.Viewer.Verify(
      c => c.AssistConsentResponded(It.Is<AssistConsentRespondedDto>(dto =>
        dto.SessionId == session.SessionId &&
        dto.ViewerId == viewer.ViewerId &&
        dto.Approved &&
        dto.AccessToken == viewer.AccessToken)),
      Times.Once);
    clients.Assist.Verify(
      c => c.AssistSessionStarted(It.Is<AssistSessionStartedDto>(dto =>
        dto.SessionId == session.SessionId &&
        dto.ViewerId == viewer.ViewerId &&
        dto.AccessToken == viewer.AccessToken &&
        dto.ViewerEmail == "jane@example.com")),
      Times.Once);
  }

  /// <summary>
  /// Both halves of the credential go to the cache, so an approval queued against one peer cannot
  /// activate whichever peer happens to be pending later.
  /// </summary>
  [Fact]
  public async Task RespondToAssistConsent_ApprovedWithAnotherViewersNonce_FailsAndLeavesBothPending()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var first = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var second = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(
      new(session.SessionId, first.ViewerId, true, second.ConsentNonce!.Value));

    Assert.False(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal(AssistSessionStatus.WaitingForViewer, stored.Status);
    Assert.All(stored.Viewers, viewer => Assert.Equal(AssistViewerStatus.PendingConsent, viewer.Status));
    clients.Viewer.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
    clients.Viewer2.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
  }

  [Fact]
  public async Task RespondToAssistConsent_ApprovedWithStaleNonce_FailsAndLeavesViewerPending()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(new(session.SessionId, viewer.ViewerId, true, Guid.NewGuid()));

    Assert.False(result.IsSuccess);
    Assert.Equal(AssistViewerStatus.PendingConsent, (await GetSessionAsync(cache, session.SessionId)).Viewers.Single().Status);
    clients.Viewer.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
  }

  /// <summary>
  /// Pairs with the join test above: the budget refreshes on the customer's approval, which is the
  /// only signal in the flow that a human actually let this technician in.
  /// </summary>
  [Fact]
  public async Task RespondToAssistConsent_Approved_ResetsTheAttemptBudget()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenant = await testApp.Services.CreateTestTenant();
    var user = await testApp.Services.CreateTestUser(tenant.Id);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenant.Id, "assist-conn-1", ct);
    await GrantAssistConnectAsync(testApp, user, tenant.Id);
    var (hub, _) = await CreateHubAsync(testApp, user, tenant.Id, connectionId: "viewer-conn-1");
    var (assistHub, _) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    for (var i = 0; i < 9; i++)
    {
      Assert.False((await hub.JoinAssistSession(new("123456789"))).IsSuccess);
    }

    _ = await hub.JoinAssistSession(new(session.Code));
    var viewer = (await GetSessionAsync(cache, session.SessionId)).Viewers.Single();
    Assert.True((await assistHub.RespondToAssistConsent(
      new(session.SessionId, viewer.ViewerId, true, viewer.ConsentNonce!.Value))).IsSuccess);

    // A full budget is available again, so ten more typos still answer "invalid code" rather than the
    // refusal, and only the eleventh is refused outright.
    for (var i = 0; i < 10; i++)
    {
      Assert.Equal(JoinRejectedMessage, (await hub.JoinAssistSession(new("123456789"))).Reason);
    }

    Assert.Contains("Too many invalid codes", (await hub.JoinAssistSession(new("123456789"))).Reason);
  }

  [Fact]
  public async Task RespondToAssistConsent_DeniedWithStaleNonce_LeavesViewerInPlace()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(new(session.SessionId, viewer.ViewerId, false, Guid.NewGuid()));

    Assert.True(result.IsSuccess);
    Assert.Single((await GetSessionAsync(cache, session.SessionId)).Viewers);
    clients.Viewer.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
  }

  /// <summary>
  /// A declined joiner leaves, and the technician already connected keeps their session. Under the
  /// single-peer design a decline tore the whole session down, which is what this pins against
  /// regressing.
  /// </summary>
  [Fact]
  public async Task RespondToAssistConsent_Denied_DropsThatViewerAndKeepsTheActiveOne()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var working = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    _ = await cache.TryActivateAsync(session.SessionId, _assistTenantId, working.ViewerId, working.ConsentNonce!.Value, ct);
    var declined = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-2");
    var (hub, clients) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(
      new(session.SessionId, declined.ViewerId, false, declined.ConsentNonce!.Value));

    Assert.True(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal([working.ViewerId], stored.Viewers.Select(x => x.ViewerId).ToList());
    Assert.Equal(AssistSessionStatus.Active, stored.Status);
    clients.Viewer2.Verify(
      c => c.AssistConsentResponded(It.Is<AssistConsentRespondedDto>(dto =>
        dto.ViewerId == declined.ViewerId &&
        !dto.Approved &&
        dto.Reason == AssistConsentRespondedReason.Declined &&
        dto.AccessToken == null)),
      Times.Once);
    clients.Viewer.Verify(c => c.AssistSessionEnded(It.IsAny<AssistSessionEndedDto>()), Times.Never);
  }

  [Fact]
  public async Task RespondToAssistConsent_EmptyViewerId_RejectsAsAnOutOfDateApp()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var (hub, _) = await CreateHubAsync(testApp, user: null, connectionId: "assist-conn-1");

    // A pre-ViewerId assist app sends no viewer id, which MessagePack decodes as Guid.Empty. The hub
    // names the version skew rather than reporting a stale prompt.
    var result = await hub.RespondToAssistConsent(new(session.SessionId, Guid.Empty, true, Guid.NewGuid()));

    Assert.False(result.IsSuccess);
    Assert.Contains("out of date", result.Reason);
  }

  [Fact]
  public async Task RespondToAssistConsent_FromWrongConnection_ReturnsUnauthorized()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(_assistTenantId, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(cache, session, _assistTenantId, "viewer-conn-1");
    var (hub, _) = await CreateHubAsync(testApp, user: null, connectionId: "someone-else");

    var result = await hub.RespondToAssistConsent(
      new(session.SessionId, viewer.ViewerId, true, viewer.ConsentNonce!.Value));

    Assert.False(result.IsSuccess);
    Assert.Equal("Unauthorized.", result.Reason);
    Assert.Equal(AssistViewerStatus.PendingConsent, (await GetSessionAsync(cache, session.SessionId)).Viewers.Single().Status);
  }

  /// <summary>
  /// The consent response is keyed on the assist connection, so a tenant B technician who happens to
  /// hold that connection id cannot answer for a tenant A session. Without the tenant filter the
  /// ownership check would pass and the technician would approve themselves in, receiving the access
  /// token.
  /// </summary>
  [Fact]
  public async Task RespondToAssistConsent_TechnicianFromAnotherTenant_ReturnsFailureAndLeavesViewerPending()
  {
    var ct = TestContext.Current.CancellationToken;
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    var tenantA = await testApp.Services.CreateTestTenant("Tenant A");
    var tenantB = await testApp.Services.CreateTestTenant("Tenant B");
    var techB = await testApp.Services.CreateTestUser(tenantB.Id, email: "tech-b@example.com");
    var cache = GetCache(testApp);
    var session = await cache.CreateAsync(tenantA.Id, "assist-conn-1", ct);
    var viewer = await BeginConsentAsync(
      cache,
      session,
      tenantA.Id,
      "viewer-conn-1",
      displayName: "Tech B",
      email: "tech-b@example.com");
    var (hub, clients) = await CreateHubAsync(testApp, techB, tenantB.Id, connectionId: "assist-conn-1");

    var result = await hub.RespondToAssistConsent(
      new(session.SessionId, viewer.ViewerId, true, viewer.ConsentNonce!.Value));

    Assert.False(result.IsSuccess);
    var stored = await GetSessionAsync(cache, session.SessionId);
    Assert.Equal(AssistViewerStatus.PendingConsent, stored.Viewers.Single().Status);
    Assert.Equal("assist-conn-1", stored.AssistConnectionId);
    Assert.Equal(tenantA.Id, stored.TenantId);
    clients.Viewer.Verify(c => c.AssistConsentResponded(It.IsAny<AssistConsentRespondedDto>()), Times.Never);
    clients.Assist.Verify(c => c.AssistSessionStarted(It.IsAny<AssistSessionStartedDto>()), Times.Never);
  }

  /// <summary>
  /// Proxies keyed by connection id, so a test can tell which side was notified. An unmatched id
  /// resolves to a loose mock, so an assertion on the wrong side fails loudly.
  /// </summary>
  private static HubClients AttachClientProxies(AssistHub hub)
  {
    var assistClientProxy = new Mock<IAssistHubClient>();
    var viewerClientProxy = new Mock<IAssistHubClient>();
    var secondViewerClientProxy = new Mock<IAssistHubClient>();
    var clients = new Mock<IHubCallerClients<IAssistHubClient>>();
    clients.Setup(c => c.Client("assist-conn-1")).Returns(assistClientProxy.Object);
    clients.Setup(c => c.Client("viewer-conn-1")).Returns(viewerClientProxy.Object);
    clients.Setup(c => c.Client("viewer-conn-2")).Returns(secondViewerClientProxy.Object);
    clients.Setup(c => c.Client(It.Is<string>(id =>
        id != "assist-conn-1" && id != "viewer-conn-1" && id != "viewer-conn-2")))
      .Returns(Mock.Of<IAssistHubClient>());
    AttachClients(hub, clients.Object);
    return new HubClients(assistClientProxy, viewerClientProxy, secondViewerClientProxy);
  }

  /// <summary>
  /// SignalR populates a hub's typed Clients proxy during activation. Unit tests construct the hub
  /// directly, so the backing field is set through reflection here.
  /// </summary>
  private static void AttachClients(AssistHub hub, IHubCallerClients<IAssistHubClient> clients)
  {
    var field = typeof(Hub<IAssistHubClient>)
      .GetField("_clients", BindingFlags.Instance | BindingFlags.NonPublic);

    Assert.NotNull(field);
    field!.SetValue(hub, clients);
  }

  /// <summary>
  /// Puts one technician into a session waiting on the customer's answer. The cross-tenant tests hand
  /// a tenant A session the connection and user id of a tenant B caller, so only the tenant filter can
  /// refuse that caller.
  /// </summary>
  private static async Task<AssistViewer> BeginConsentAsync(
    IAssistSessionCache cache,
    AssistSession session,
    Guid tenantId,
    string viewerConnectionId,
    Guid? viewerUserId = null,
    string displayName = "Jane",
    string? email = null)
  {
    var viewer = await cache.TryBeginConsentAsync(
      session.SessionId,
      tenantId,
      viewerConnectionId,
      viewerUserId ?? Guid.NewGuid(),
      displayName,
      email,
      TestContext.Current.CancellationToken);

    Assert.NotNull(viewer);
    Assert.NotNull(viewer.ConsentNonce);
    return viewer;
  }

  private static ClaimsPrincipal CreateAnonymousPrincipal() =>
    new(new ClaimsIdentity(authenticationType: null));

  private static async Task<(AssistHub Hub, HubClients Clients)> CreateHubAsync(
    TestApp testApp,
    AppUser? user,
    Guid? tenantId = null,
    string? connectionId = null,
    PartitionedRateLimiter<HubCallerContext>? sessionCreateLimiter = null,
    bool withTenantClaim = true)
  {
    var scope = testApp.Services.CreateScope();
    var hub = new AssistHub(
      scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(),
      testApp.Services.GetRequiredService<IAssistSessionCache>(),
      testApp.Services.GetRequiredService<IAssistJoinAttemptTracker>(),
      sessionCreateLimiter
        ?? testApp.Services.GetRequiredService<PartitionedRateLimiter<HubCallerContext>>(),
      scope.ServiceProvider.GetRequiredService<IPermissionEvaluator>(),
      scope.ServiceProvider.GetRequiredService<IResourceDescriptorFactory>(),
      testApp.Services.GetRequiredService<ILogger<AssistHub>>());

    var principal = user is null
      ? CreateAnonymousPrincipal()
      : CreatePrincipal(user, tenantId ?? Guid.NewGuid(), withTenantClaim);
    hub.Context = new TestHubCallerContext(principal, connectionId);
    var clients = AttachClientProxies(hub);

    await Task.CompletedTask;
    return (hub, clients);
  }

  /// <summary>
  /// Builds a hub over a supplied cache so a test can simulate a transition between two cache reads.
  /// The end and disconnect paths under test use only the cache, the logger, and the caller context.
  /// </summary>
  private static (AssistHub Hub, HubClients Clients) CreateHubWithCache(IAssistSessionCache cache, string connectionId)
  {
    var hub = new AssistHub(
      null!,
      cache,
      Mock.Of<IAssistJoinAttemptTracker>(),
      Mock.Of<PartitionedRateLimiter<HubCallerContext>>(),
      Mock.Of<IPermissionEvaluator>(),
      Mock.Of<IResourceDescriptorFactory>(),
      NullLogger<AssistHub>.Instance);
    hub.Context = new TestHubCallerContext(CreateAnonymousPrincipal(), connectionId);
    return (hub, AttachClientProxies(hub));
  }

  private static ClaimsPrincipal CreatePrincipal(AppUser user, Guid tenantId, bool withTenantClaim = true)
  {
    var claims = new List<Claim>
    {
      new(UserClaimTypes.UserId, user.Id.ToString()),
      new(UserClaimTypes.AuthenticationMethod, "test"),
      new(PrincipalClaimTypes.PrincipalType, PrincipalClaimValues.User),
      new(PrincipalClaimTypes.PrincipalId, user.Id.ToString()),
      new(ClaimTypes.Name, user.UserName ?? "test-user")
    };

    if (withTenantClaim)
    {
      claims.Add(new Claim(UserClaimTypes.TenantId, tenantId.ToString()));
    }

    return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
  }

  private static IAssistSessionCache GetCache(TestApp testApp) =>
    testApp.Services.GetRequiredService<IAssistSessionCache>();

  private static async Task<AssistSession> GetSessionAsync(IAssistSessionCache cache, Guid sessionId)
  {
    var session = await cache.TryGetAsync(sessionId, tenantId: null, TestContext.Current.CancellationToken);
    Assert.NotNull(session);
    return session;
  }

  private static async Task GrantAssistConnectAsync(TestApp testApp, AppUser user, Guid tenantId)
  {
    using var scope = testApp.Services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    db.PermissionAssignments.Add(PermissionAssignment.CreateGrant(
      PermissionPrincipalKind.User,
      user.Id,
      PermissionNames.AssistSessionsConnect,
      PermissionScopeKind.Tenant,
      tenantId,
      tenantId,
      createdBy: null));
    await db.SaveChangesAsync(TestContext.Current.CancellationToken);
  }

  private static AssistViewer MakeViewer(string connectionId, AssistViewerStatus status = AssistViewerStatus.Active) =>
    new(
      Guid.NewGuid(),
      connectionId,
      Guid.NewGuid().ToString(),
      "Jane",
      null,
      "token",
      status,
      DateTimeOffset.UtcNow,
      DateTimeOffset.UtcNow,
      Guid.NewGuid());

  /// <summary>
  /// The mock proxies the hub notifies, one per known connection id, so an assertion can tell which
  /// side received a push.
  /// </summary>
  private sealed record HubClients(
    Mock<IAssistHubClient> Assist,
    Mock<IAssistHubClient> Viewer,
    Mock<IAssistHubClient> Viewer2);

  private sealed class TestHubCallerContext : HubCallerContext
  {
    private readonly CancellationTokenSource _connectionAborted = new();

    public TestHubCallerContext(ClaimsPrincipal user, string? connectionId = null)
    {
      User = user;
      UserIdentifier = user.FindFirst(UserClaimTypes.UserId)?.Value;
      ConnectionId = connectionId ?? Guid.NewGuid().ToString();
    }

    public override CancellationToken ConnectionAborted => _connectionAborted.Token;
    public override string ConnectionId { get; }
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
    public override ClaimsPrincipal User { get; }
    public override string? UserIdentifier { get; }

    public override void Abort()
    {
      _connectionAborted.Cancel();
    }
  }
}
