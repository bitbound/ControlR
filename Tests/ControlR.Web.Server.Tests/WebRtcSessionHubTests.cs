using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Services.WebRtc;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Security.Claims;

namespace ControlR.Web.Server.Tests;

// The relay's whole contract is: only the one peer of the sender ever sees a payload, and only
// after the possession token admitted the sender. These pin both halves.
public class WebRtcSessionHubTests
{
  private static readonly Guid _tenantId = Guid.NewGuid();
  private readonly Dictionary<string, Mock<IWebRtcSessionHubClient>> _proxies = [];
  private readonly WebRtcSessionRegistry _registry = new();
  private readonly Dictionary<string, Guid> _userIds = [];

  [Fact]
  public async Task JoinWebRtcSession_FirstParticipant_ReceivesItsOwnToken()
  {
    var hub = CreateHub("conn-1");

    var result = await hub.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.True(result.IsSuccess);
    Assert.Equal(32, result.Value!.Length);
    Assert.True(result.Value.All(Uri.IsHexDigit));
  }

  [Fact]
  public async Task JoinWebRtcSession_SameConnectionRejoining_KeepsItsOriginalToken()
  {
    var hub = CreateHub("conn-1");
    var joined = await hub.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));

    var again = await hub.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.True(again.IsSuccess);
    Assert.Equal(joined.Value, again.Value);
  }

  [Fact]
  public async Task JoinWebRtcSession_SecondParticipantWithAPaddedToken_IsRejected()
  {
    var joined = await CreateHub("conn-1").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", null));

    var result = await CreateHub("conn-2").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", " " + joined.Value + " "));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.PermissionDenied, result.FailureCode);
  }

  [Fact]
  public async Task JoinWebRtcSession_SecondParticipantWithoutTheToken_IsRejected()
  {
    _ = await CreateHub("conn-1").JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));

    var result = await CreateHub("conn-2")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.PermissionDenied, result.FailureCode);
  }

  [Fact]
  public async Task JoinWebRtcSession_SecondParticipantWithTheToken_Joins()
  {
    var joined = await CreateHub("conn-1").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", null));

    var result = await CreateHub("conn-2").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    Assert.True(result.IsSuccess);
    Assert.NotEqual(joined.Value, result.Value);
  }

  [Fact]
  public async Task JoinWebRtcSession_ThirdParticipant_IsRejected()
  {
    var joined = await CreateHub("conn-1").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", null));
    _ = await CreateHub("conn-2").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    var result = await CreateHub("conn-3").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.AlreadyExists, result.FailureCode);
  }

  [Fact]
  public async Task JoinWebRtcSession_WhenOnePrincipalIsAtItsSessionLimit_OtherPrincipalsAreUnaffected()
  {
    // One principal spread over many connections is still one principal: the cap keys on the
    // durable claims, not the connection.
    for (var i = 0; i < WebRtcSessionRegistry.MaxSessionsPerUser; i++)
    {
      var joined = await CreateHub($"conn-{i}", "user-a")
        .JoinWebRtcSession(new JoinWebRtcSessionRequestDto($"session-{i}", null));
      Assert.True(joined.IsSuccess);
    }

    var eleventh = await CreateHub("conn-over", "user-a")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-over", null));
    Assert.False(eleventh.IsSuccess);

    var other = await CreateHub("conn-b", "user-b")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-b", null));
    Assert.True(other.IsSuccess);
  }

  [Fact]
  public async Task JoinWebRtcSession_WhenTheCallerClaimsAreUnusable_IsRejected()
  {
    var clients = new Mock<IHubCallerClients<IWebRtcSessionHubClient>>();
    var hub = new WebRtcSessionHub(_registry, NullLogger<WebRtcSessionHub>.Instance)
    {
      Clients = clients.Object,
      Context = new TestHubCallerContext("conn-anon", new ClaimsPrincipal())
    };

    var result = await hub.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.PermissionDenied, result.FailureCode);
  }

  [Fact]
  public async Task JoinWebRtcSession_WhenTheUserLeavesASession_TheSlotOpensAgain()
  {
    var hubs = new List<WebRtcSessionHub>();
    for (var i = 0; i < WebRtcSessionRegistry.MaxSessionsPerUser; i++)
    {
      var hub = CreateHub($"conn-{i}", "user-a");
      hubs.Add(hub);
      var joined = await hub.JoinWebRtcSession(new JoinWebRtcSessionRequestDto($"session-{i}", null));
      Assert.True(joined.IsSuccess);
    }

    _ = await hubs[0].LeaveWebRtcSession(new LeaveWebRtcSessionRequestDto("session-0"));

    var replacement = await CreateHub("conn-replacement", "user-a")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-new", null));
    Assert.True(replacement.IsSuccess);
  }

  [Fact]
  public async Task JoinWebRtcSession_WithABlankSessionId_IsRejected()
  {
    var result = await CreateHub("conn-1").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto(" ", null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.InvalidInput, result.FailureCode);
  }

  [Fact]
  public async Task LeaveWebRtcSession_WhenNotAParticipant_IsStillOk()
  {
    var hub = CreateHub("conn-outsider");

    var result = await hub.LeaveWebRtcSession(new LeaveWebRtcSessionRequestDto("session-1"));

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task LeaveWebRtcSession_WithAPeerPresent_NotifiesThePeerWithItsToken()
  {
    var creator = CreateHub("conn-1");
    var joined = await creator.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));
    var joiner = await CreateHub("conn-2").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    var result = await creator.LeaveWebRtcSession(new LeaveWebRtcSessionRequestDto("session-1"));

    Assert.True(result.IsSuccess);
    PeerProxy("conn-2").Verify(
      x => x.PeerGone(new WebRtcPeerGoneDto("session-1", joiner.Value)),
      Times.Once);
  }

  [Fact]
  public async Task OnDisconnectedAsync_FromMultipleSessions_NotifiesEveryPeer()
  {
    var shared = CreateHub("conn-1");
    var first = await shared.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));
    var second = await shared.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-2", null));
    var peerOne = await CreateHub("conn-2", "user-b")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", first.Value));
    var peerTwo = await CreateHub("conn-3", "user-c")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-2", second.Value));

    await shared.OnDisconnectedAsync(exception: null);

    PeerProxy("conn-2").Verify(
      x => x.PeerGone(new WebRtcPeerGoneDto("session-1", peerOne.Value)),
      Times.Once);
    PeerProxy("conn-3").Verify(
      x => x.PeerGone(new WebRtcPeerGoneDto("session-2", peerTwo.Value)),
      Times.Once);

    // Both sessions released the departed connection, so neither peer can relay to it any more.
    var relay = await CreateHub("conn-2", "user-b")
      .SendSdpOffer(new WebRtcSdpMessageDto("session-1", "offer", "v=0"));
    Assert.False(relay.IsSuccess);
    Assert.Equal(OperationFailureCode.NotFound, relay.FailureCode);
  }

  [Fact]
  public async Task OnDisconnectedAsync_WhenAPeerSendThrows_StillNotifiesTheOtherPeers()
  {
    var shared = CreateHub("conn-1");
    var first = await shared.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));
    var second = await shared.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-2", null));
    _ = await CreateHub("conn-2", "user-b")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", first.Value));
    var peerTwo = await CreateHub("conn-3", "user-c")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-2", second.Value));
    PeerProxy("conn-2")
      .Setup(x => x.PeerGone(It.IsAny<WebRtcPeerGoneDto>()))
      .ThrowsAsync(new InvalidOperationException("the peer vanished mid-invocation"));

    await shared.OnDisconnectedAsync(exception: null);

    PeerProxy("conn-3").Verify(
      x => x.PeerGone(new WebRtcPeerGoneDto("session-2", peerTwo.Value)),
      Times.Once);
  }

  [Fact]
  public async Task OnDisconnectedAsync_WithAPeerPresent_NotifiesThePeerAndKeepsTheSessionOpen()
  {
    var creator = CreateHub("conn-1");
    var joined = await creator.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));
    var joiner = await CreateHub("conn-2").JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    await creator.OnDisconnectedAsync(exception: null);

    PeerProxy("conn-2").Verify(
      x => x.PeerGone(new WebRtcPeerGoneDto("session-1", joiner.Value)),
      Times.Once);

    // The token belongs to a participant, not to the session. The departed creator's token no
    // longer matches, but the token PeerGone gave the survivor admits a replacement.
    var stale = await CreateHub("conn-3")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", joined.Value));
    Assert.False(stale.IsSuccess);
    Assert.Equal(OperationFailureCode.PermissionDenied, stale.FailureCode);

    var replacement = await CreateHub("conn-3")
      .JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", joiner.Value));
    Assert.True(replacement.IsSuccess);
  }

  [Fact]
  public async Task SendIceCandidate_EndOfCandidates_IsRelayedToThePeer()
  {
    var (offerer, _) = await CreateJoinedPair();
    var endOfCandidates = new WebRtcIceCandidateMessageDto("session-1", null, null, null, null);

    var result = await offerer.SendIceCandidate(endOfCandidates);

    Assert.True(result.IsSuccess);
    PeerProxy("conn-2").Verify(x => x.ReceiveIceCandidate(endOfCandidates), Times.Once);
  }

  [Fact]
  public async Task SendIceCandidate_FromAConnectionNotInTheSession_FailsAndRelaysNothing()
  {
    var (_, _) = await CreateJoinedPair();
    var candidate = new WebRtcIceCandidateMessageDto("session-1", "candidate:1 1 UDP 2130706431 10.0.0.1 5000 typ host", "0", 0, null);

    var result = await CreateHub("conn-3").SendIceCandidate(candidate);

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.NotFound, result.FailureCode);
    PeerProxy("conn-1").Verify(x => x.ReceiveIceCandidate(It.IsAny<WebRtcIceCandidateMessageDto>()), Times.Never);
    PeerProxy("conn-2").Verify(x => x.ReceiveIceCandidate(It.IsAny<WebRtcIceCandidateMessageDto>()), Times.Never);
  }

  [Theory]
  [InlineData("")]
  [InlineData(" ")]
  [InlineData("long")]
  public async Task SendIceCandidate_WhenTheCandidateIsBlankOrOversized_IsRejected(string shape)
  {
    var candidateString = shape == "long" ? new string('c', WebRtcSessionHub.MaxCandidateLength + 1) : shape;
    var (offerer, _) = await CreateJoinedPair();

    var result = await offerer.SendIceCandidate(
      new WebRtcIceCandidateMessageDto("session-1", candidateString, null, null, null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.InvalidInput, result.FailureCode);
  }

  [Fact]
  public async Task SendSdpAnswer_WhenTheDescriptionIsOversized_IsRejected()
  {
    var (_, answerer) = await CreateJoinedPair();

    var result = await answerer.SendSdpAnswer(
      new WebRtcSdpMessageDto(
        "session-1",
        "ANSWER",
        new string('a', WebRtcSessionHub.MaxSdpLength + 1)));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.InvalidInput, result.FailureCode);
  }

  [Fact]
  public async Task SendSdpOffer_AnswerTypedDescription_IsRejected()
  {
    var (offerer, _) = await CreateJoinedPair();

    var result = await offerer.SendSdpOffer(
      new WebRtcSdpMessageDto("session-1", "answer", "v=0"));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.InvalidInput, result.FailureCode);
    PeerProxy("conn-2").Verify(
      x => x.ReceiveSdpOffer(It.IsAny<WebRtcSdpMessageDto>()),
      Times.Never);
  }

  [Fact]
  public async Task SendSdpOffer_OfferFromTheJoinedPair_IsRelayedToThePeerOnly()
  {
    var (offerer, _) = await CreateJoinedPair();
    var offer = new WebRtcSdpMessageDto("session-1", "offer", "v=0\r\n");

    var result = await offerer.SendSdpOffer(offer);

    Assert.True(result.IsSuccess);
    PeerProxy("conn-2").Verify(x => x.ReceiveSdpOffer(offer), Times.Once);
    PeerProxy("conn-2").Verify(x => x.ReceiveSdpAnswer(It.IsAny<WebRtcSdpMessageDto>()), Times.Never);
    PeerProxy("conn-1").Verify(x => x.ReceiveSdpOffer(It.IsAny<WebRtcSdpMessageDto>()), Times.Never);
  }

  [Fact]
  public async Task SendSdp_WhenTheCallerNeverJoined_FailsWithNotFound()
  {
    _ = await CreateJoinedPair();

    var result = await CreateHub("conn-3").SendSdpOffer(
      new WebRtcSdpMessageDto("session-1", "offer", "v=0"));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.NotFound, result.FailureCode);
  }

  private static WebRtcSessionHub CreateHubWithRegistry(
    WebRtcSessionRegistry registry,
    string connectionId,
    ClaimsPrincipal principal,
    Dictionary<string, Mock<IWebRtcSessionHubClient>> proxies)
  {
    var clients = new Mock<IHubCallerClients<IWebRtcSessionHubClient>>();
    _ = clients
      .Setup(x => x.Client(It.IsAny<string>()))
      .Returns((string id) => GetProxy(proxies, id).Object);

    return new WebRtcSessionHub(registry, NullLogger<WebRtcSessionHub>.Instance)
    {
      Clients = clients.Object,
      Context = new TestHubCallerContext(connectionId, principal)
    };
  }

  private static Mock<IWebRtcSessionHubClient> GetProxy(
    Dictionary<string, Mock<IWebRtcSessionHubClient>> proxies,
    string connectionId)
  {
    if (!proxies.TryGetValue(connectionId, out var proxy))
    {
      proxy = new Mock<IWebRtcSessionHubClient>();
      proxies[connectionId] = proxy;
    }

    return proxy;
  }

  private WebRtcSessionHub CreateHub(string connectionId, string? userKey = null) =>
    CreateHubWithRegistry(_registry, connectionId, CreatePrincipal(userKey ?? connectionId), _proxies);

  private async Task<(WebRtcSessionHub Offerer, WebRtcSessionHub Answerer)> CreateJoinedPair()
  {
    var offerer = CreateHub("conn-1");
    var joined = await offerer.JoinWebRtcSession(new JoinWebRtcSessionRequestDto("session-1", null));
    var answerer = CreateHub("conn-2");
    _ = await answerer.JoinWebRtcSession(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));
    return (offerer, answerer);
  }

  private ClaimsPrincipal CreatePrincipal(string userKey)
  {
    if (!_userIds.TryGetValue(userKey, out var userId))
    {
      userId = Guid.NewGuid();
      _userIds[userKey] = userId;
    }

    var identity = new ClaimsIdentity(
      [
        new Claim(PrincipalClaimTypes.PrincipalType, PrincipalClaimValues.User),
        new Claim(PrincipalClaimTypes.PrincipalId, userId.ToString()),
        new Claim(UserClaimTypes.TenantId, _tenantId.ToString())
      ],
      "Test");
    return new ClaimsPrincipal(identity);
  }

  private Mock<IWebRtcSessionHubClient> PeerProxy(string connectionId) =>
    GetProxy(_proxies, connectionId);

  private sealed class TestHubCallerContext : HubCallerContext
  {
    private readonly CancellationTokenSource _connectionAborted = new();

    public TestHubCallerContext(string connectionId, ClaimsPrincipal user)
    {
      ConnectionId = connectionId;
      User = user;
    }

    public override CancellationToken ConnectionAborted => _connectionAborted.Token;
    public override string ConnectionId { get; }
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
    public override ClaimsPrincipal User { get; }
    public override string? UserIdentifier => null;

    public override void Abort()
    {
      _connectionAborted.Cancel();
    }
  }
}
