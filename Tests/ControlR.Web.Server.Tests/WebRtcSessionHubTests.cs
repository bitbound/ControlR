using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Services.WebRtc;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Moq;
using System.Security.Claims;

namespace ControlR.Web.Server.Tests;

// The relay's whole contract is: only the one peer of the sender ever sees a payload, and only
// after the possession token admitted the sender. These pin both halves.
public class WebRtcSessionHubTests
{
  private readonly Dictionary<string, Mock<IWebRtcSessionHubClient>> _proxies = [];
  private readonly WebRtcSessionRegistry _registry = new();

  [Fact]
  public async Task JoinWebRtcSession_FirstParticipant_ReceivesItsOwnToken()
  {
    var hub = CreateHub("conn-1");

    var result = await hub.JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.True(result.IsSuccess);
    Assert.Equal(32, result.Value!.Length);
    Assert.True(result.Value.All(Uri.IsHexDigit));
  }

  [Fact]
  public async Task JoinWebRtcSession_SameConnectionRejoining_KeepsItsOriginalToken()
  {
    var hub = CreateHub("conn-1");
    var joined = await hub.JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));

    var again = await hub.JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.True(again.IsSuccess);
    Assert.Equal(joined.Value, again.Value);
  }

  [Fact]
  public async Task JoinWebRtcSession_SecondParticipantWithoutTheToken_IsRejected()
  {
    _ = await CreateHub("conn-1").JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));

    var result = await CreateHub("conn-2")
      .JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.PermissionDenied, result.FailureCode);
  }

  [Fact]
  public async Task JoinWebRtcSession_SecondParticipantWithTheToken_Joins()
  {
    var joined = await CreateHub("conn-1").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", null));

    var result = await CreateHub("conn-2").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    Assert.True(result.IsSuccess);
    Assert.NotEqual(joined.Value, result.Value);
  }

  [Fact]
  public async Task JoinWebRtcSession_ThirdParticipant_IsRejected()
  {
    var joined = await CreateHub("conn-1").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", null));
    _ = await CreateHub("conn-2").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    var result = await CreateHub("conn-3").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.AlreadyExists, result.FailureCode);
  }

  [Fact]
  public async Task JoinWebRtcSession_WithABlankSessionId_IsRejected()
  {
    var result = await CreateHub("conn-1").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto(" ", null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.InvalidInput, result.FailureCode);
  }

  [Fact]
  public async Task LeaveWebRtcSession_WhenNotAParticipant_IsStillOk()
  {
    var hub = CreateHub("conn-outsider");

    var result = await hub.LeaveWebRtcSessionAsync(new LeaveWebRtcSessionRequestDto("session-1"));

    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task LeaveWebRtcSession_WithAPeerPresent_NotifiesThePeer()
  {
    var creator = CreateHub("conn-1");
    var joined = await creator.JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));
    _ = await CreateHub("conn-2").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    var result = await creator.LeaveWebRtcSessionAsync(new LeaveWebRtcSessionRequestDto("session-1"));

    Assert.True(result.IsSuccess);
    PeerProxy("conn-2").Verify(
      x => x.PeerGone(new WebRtcPeerGoneDto("session-1")),
      Times.Once);
  }

  [Fact]
  public async Task OnDisconnectedAsync_WithAPeerPresent_NotifiesThePeerAndKeepsTheSessionOpen()
  {
    var creator = CreateHub("conn-1");
    var joined = await creator.JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));
    var joiner = await CreateHub("conn-2").JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));

    await creator.OnDisconnectedAsync(exception: null);

    PeerProxy("conn-2").Verify(x => x.PeerGone(new WebRtcPeerGoneDto("session-1")), Times.Once);

    // The token belongs to a participant, not to the session. The departed creator's token no
    // longer matches, but the remaining joiner's token still admits a replacement.
    var stale = await CreateHub("conn-3")
      .JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", joined.Value));
    Assert.False(stale.IsSuccess);
    Assert.Equal(OperationFailureCode.PermissionDenied, stale.FailureCode);

    var replacement = await CreateHub("conn-3")
      .JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", joiner.Value));
    Assert.True(replacement.IsSuccess);
  }

  [Fact]
  public async Task SendIceCandidate_EndOfCandidates_IsRelayedToThePeer()
  {
    var (offerer, _) = await CreateJoinedPair();
    var endOfCandidates = new WebRtcIceCandidateMessageDto("session-1", null, null, null, null);

    var result = await offerer.SendIceCandidateAsync(endOfCandidates);

    Assert.True(result.IsSuccess);
    PeerProxy("conn-2").Verify(x => x.ReceiveIceCandidate(endOfCandidates), Times.Once);
  }

  [Fact]
  public async Task SendIceCandidate_FromAConnectionNotInTheSession_FailsAndRelaysNothing()
  {
    var (_, _) = await CreateJoinedPair();
    var candidate = new WebRtcIceCandidateMessageDto("session-1", "candidate:1 1 UDP 2130706431 10.0.0.1 5000 typ host", "0", 0, null);

    var result = await CreateHub("conn-3").SendIceCandidateAsync(candidate);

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

    var result = await offerer.SendIceCandidateAsync(
      new WebRtcIceCandidateMessageDto("session-1", candidateString, null, null, null));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.InvalidInput, result.FailureCode);
  }

  [Fact]
  public async Task SendSdpAnswer_WhenTheDescriptionIsOversized_IsRejected()
  {
    var (_, answerer) = await CreateJoinedPair();

    var result = await answerer.SendSdpAnswerAsync(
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

    var result = await offerer.SendSdpOfferAsync(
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

    var result = await offerer.SendSdpOfferAsync(offer);

    Assert.True(result.IsSuccess);
    PeerProxy("conn-2").Verify(x => x.ReceiveSdpOffer(offer), Times.Once);
    PeerProxy("conn-2").Verify(x => x.ReceiveSdpAnswer(It.IsAny<WebRtcSdpMessageDto>()), Times.Never);
    PeerProxy("conn-1").Verify(x => x.ReceiveSdpOffer(It.IsAny<WebRtcSdpMessageDto>()), Times.Never);
  }

  [Fact]
  public async Task SendSdp_WhenTheCallerNeverJoined_FailsWithNotFound()
  {
    _ = await CreateJoinedPair();

    var result = await CreateHub("conn-3").SendSdpOfferAsync(
      new WebRtcSdpMessageDto("session-1", "offer", "v=0"));

    Assert.False(result.IsSuccess);
    Assert.Equal(OperationFailureCode.NotFound, result.FailureCode);
  }

  private static WebRtcSessionHub CreateHubWithRegistry(
    WebRtcSessionRegistry registry,
    string connectionId,
    Dictionary<string, Mock<IWebRtcSessionHubClient>> proxies)
  {
    var clients = new Mock<IHubCallerClients<IWebRtcSessionHubClient>>();
    _ = clients
      .Setup(x => x.Client(It.IsAny<string>()))
      .Returns((string id) => GetProxy(proxies, id).Object);

    return new WebRtcSessionHub(registry)
    {
      Clients = clients.Object,
      Context = new TestHubCallerContext(connectionId)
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

  private WebRtcSessionHub CreateHub(string connectionId) =>
    CreateHubWithRegistry(_registry, connectionId, _proxies);

  private async Task<(WebRtcSessionHub Offerer, WebRtcSessionHub Answerer)> CreateJoinedPair()
  {
    var offerer = CreateHub("conn-1");
    var joined = await offerer.JoinWebRtcSessionAsync(new JoinWebRtcSessionRequestDto("session-1", null));
    var answerer = CreateHub("conn-2");
    _ = await answerer.JoinWebRtcSessionAsync(
      new JoinWebRtcSessionRequestDto("session-1", joined.Value));
    return (offerer, answerer);
  }

  private Mock<IWebRtcSessionHubClient> PeerProxy(string connectionId) =>
    GetProxy(_proxies, connectionId);

  private sealed class TestHubCallerContext : HubCallerContext
  {
    private readonly CancellationTokenSource _connectionAborted = new();

    public TestHubCallerContext(string connectionId)
    {
      ConnectionId = connectionId;
    }

    public override CancellationToken ConnectionAborted => _connectionAborted.Token;
    public override string ConnectionId { get; }
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
    public override ClaimsPrincipal User { get; } = new();
    public override string? UserIdentifier => null;

    public override void Abort()
    {
      _connectionAborted.Cancel();
    }
  }
}
