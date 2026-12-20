using System.Collections.Concurrent;
using ControlR.WebRtc.DataChannels;
using ControlR.WebRtc.PeerConnection;
using ControlR.WebRtc.Sdp;
using ControlR.WebRtc.Signaling;

namespace ControlR.WebRtc.Tests.PeerConnection;

public class RTCPeerConnectionTests(ITestOutputHelper testOutput)
{
  private const string ValidCandidate = "candidate:1 1 udp 2122260223 192.0.2.1 54321 typ host";
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);
  private readonly ITestOutputHelper _testOutput = testOutput;

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AddIceCandidate_WhenTheCandidateArrivesBeforeTheAgent_IsBufferedWithoutThrowing()
  {
    await using var offerer = new RTCPeerConnection();
    await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);

    await offerer.AddIceCandidateAsync(new RTCIceCandidate(ValidCandidate, "data", 0, null), TestContext.Current.CancellationToken);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AddIceCandidate_WhenTheCandidateIsMalformed_ThrowsOnArrivalEvenBeforeTheAgent()
  {
    await using var offerer = new RTCPeerConnection();
    await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<ArgumentException>(
        () => offerer.AddIceCandidateAsync(new RTCIceCandidate("garbage", "data", 0, null), TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task AddIceCandidate_WhenTheEndSignalArrivesBeforeTheAgentStarts_IsConveyedOnlyAfterCredentialsExist()
  {
    await using var offerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    await using var answerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    var offer = await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);
    await answerer.SetRemoteDescriptionAsync(offer, TestContext.Current.CancellationToken);
    var answer = await answerer.CreateAnswerAsync(TestContext.Current.CancellationToken);

    await offerer.AddIceCandidateAsync(null, TestContext.Current.CancellationToken);
    Assert.False(offerer.RemoteEndOfCandidatesConveyed);

    await offerer.SetRemoteDescriptionAsync(answer, TestContext.Current.CancellationToken);
    Assert.False(offerer.RemoteEndOfCandidatesConveyed);

    await offerer.SetLocalDescriptionAsync(offer, TestContext.Current.CancellationToken);
    Assert.True(offerer.RemoteEndOfCandidatesConveyed);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("stun:stun.example.org?transport=udp", true)]
  [InlineData("stun:stun.example.org?transport=tcp", false)]
  [InlineData("stun:stun.example.org:0", false)]
  [InlineData("stun:stun.example.org:99999", false)]
  [InlineData("stun:stun.example.org:abc", false)]
  [InlineData("stun:[2001:db8::1]", true)]
  [InlineData("stun:", false)]
  public void ClassifyConfiguredServers_PinsTheStunGrammar(string url, bool accepted)
  {
    var (_, stun) = RTCPeerConnection.ClassifyConfiguredServers([new RTCIceServer([url])]);

    Assert.Equal(accepted, stun is not null);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ClassifyConfiguredServers_WhenEntriesMixSchemes_KeepsTurnUdpAndTheFirstStun()
  {
    var servers = new[]
    {
      new RTCIceServer(["turn:relay.example.org:3478"], "user", "secret"),
      new RTCIceServer(["turns:secure.example.org:443"], "tu", "tc"),
      new RTCIceServer(["stun:a.example.org", "stun:b.example.org"]),
      new RTCIceServer(["turn:tcp.example.org:3478?transport=tcp"]),
      new RTCIceServer(["stuns:secure.example.org"]),
      new RTCIceServer(["turn:[2001:db8::1]:3479"]),
    };

    var (turn, stun) = RTCPeerConnection.ClassifyConfiguredServers(servers);

    var relay = Assert.Single(turn, entry => entry.Host == "relay.example.org");
    Assert.Equal(3478, relay.Port);
    Assert.Equal("user", relay.Username);
    Assert.Equal("secret", relay.Credential);
    Assert.Contains(turn, entry => entry.Host == "2001:db8::1" && entry.Port == 3479);
    Assert.DoesNotContain(turn, entry => entry.Host == "tcp.example.org");
    Assert.Equal("a.example.org", stun?.Host);
    Assert.Equal(3478, stun?.Port);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CloseAsync_WhenCalledTwice_CompletesQuietly()
  {
    var connection = new RTCPeerConnection();

    await connection.CloseAsync();
    await connection.CloseAsync();

    Assert.Equal(RTCPeerConnectionState.Closed, connection.ConnectionState);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateAnswer_WhenTheOfferIsNotSet_Throws()
  {
    await using var connection = new RTCPeerConnection();

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => connection.CreateAnswerAsync(TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannelAsync_WhenNotConnected_Throws()
  {
    await using var connection = new RTCPeerConnection();

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => connection.CreateDataChannelAsync("early", cancellationToken: TestContext.Current.CancellationToken).AsTask());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateOffer_WhenCalledTwice_Throws()
  {
    await using var connection = new RTCPeerConnection();
    await connection.CreateOfferAsync(TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => connection.CreateOfferAsync(TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateOffer_WhenThePeerAlreadyOffered_Throws()
  {
    await using var peer = new RTCPeerConnection();
    await using var other = new RTCPeerConnection();
    var offer = await other.CreateOfferAsync(TestContext.Current.CancellationToken);
    await peer.SetRemoteDescriptionAsync(offer, TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => peer.CreateOfferAsync(TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task IceCandidateGenerated_WhenTheConnectionAnswered_CarriesTheAnswersMid()
  {
    // A browser offer names its m-line "0", and the answer copies that mid. Chrome refuses any
    // candidate whose sdpMid matches neither description, so the event must report the mid the
    // answer actually carries, not the constant an offer would use.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var answerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    var browserOffer = new RTCSessionDescription(
        RTCSdpType.Offer,
        "v=0\r\n" +
        "o=- 5678453168657194781 2 IN IP4 127.0.0.1\r\n" +
        "s=-\r\n" +
        "t=0 0\r\n" +
        "a=group:BUNDLE 0\r\n" +
        "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n" +
        "c=IN IP4 0.0.0.0\r\n" +
        "a=ice-ufrag:p2BV\r\n" +
        "a=ice-pwd:q9Vb78A/xGsilsTLxXyB5ttU\r\n" +
        "a=ice-options:trickle\r\n" +
        "a=fingerprint:sha-256 41:CD:01:AA:06:E7:95:D8:09:1F:1E:9C:E5:47:58:1F:73:30:97:52:3A:F5:5B:A5:05:9D:1B:25:D5:63:59:CC\r\n" +
        "a=setup:actpass\r\n" +
        "a=mid:0\r\n" +
        "a=sctp-port:5000\r\n" +
        "a=max-message-size:262144\r\n");
    var firstCandidate = new TaskCompletionSource<RTCIceCandidate>(TaskCreationOptions.RunContinuationsAsynchronously);
    answerer.IceCandidateGenerated += candidate => firstCandidate.TrySetResult(candidate);

    await answerer.SetRemoteDescriptionAsync(browserOffer, cancellation.Token);

    var answer = await answerer.CreateAnswerAsync(cancellation.Token);

    await answerer.SetLocalDescriptionAsync(answer, cancellation.Token);
    var candidate = await firstCandidate.Task.WaitAsync(_wait, cancellation.Token);

    Assert.Equal("0", candidate.SdpMid);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task SetLocalDescription_WhenTheDescriptionIsNotTheCreatedOne_Throws()
  {
    await using var offerer = new RTCPeerConnection();
    var offer = await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => offerer.SetLocalDescriptionAsync(
            new RTCSessionDescription(RTCSdpType.Answer, offer.Sdp),
            TestContext.Current.CancellationToken));

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => offerer.SetLocalDescriptionAsync(
            new RTCSessionDescription(RTCSdpType.Offer, offer.Sdp.Replace("a=setup:active", "a=setup:passive", StringComparison.Ordinal)),
            TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task SetLocalDescription_WhenTheSubscriberCallsBackIntoTheConnection_DoesNotDeadlock()
  {
    await using var offerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    await using var answerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    answerer.ConnectionStateChange += state =>
    {
      if (state == RTCPeerConnectionState.Connecting)
      {
        answerer.AddIceCandidateAsync(null).GetAwaiter().GetResult();
      }
    };

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var offer = await offerer.CreateOfferAsync(timeout.Token);
    await answerer.SetRemoteDescriptionAsync(offer, timeout.Token);
    var answer = await answerer.CreateAnswerAsync(timeout.Token);
    await offerer.SetRemoteDescriptionAsync(answer, timeout.Token);
    await offerer.SetLocalDescriptionAsync(offer, timeout.Token);

    var setLocal = answerer.SetLocalDescriptionAsync(answer, TestContext.Current.CancellationToken);
    var winner = await Task.WhenAny(setLocal, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

    Assert.True(setLocal.IsCompleted, "SetLocalDescriptionAsync stalled: a subscriber that calls back into the connection deadlocked on its gate.");
    await setLocal;
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task SetRemoteDescription_WhenCalledTwice_Throws()
  {
    await using var offerer = new RTCPeerConnection();
    await using var answerer = new RTCPeerConnection();
    var offer = await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);
    await answerer.SetRemoteDescriptionAsync(offer, TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => answerer.SetRemoteDescriptionAsync(offer, TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task SetRemoteDescription_WhenTheTypeCarriesNoSession_Throws()
  {
    await using var connection = new RTCPeerConnection();

    await Assert.ThrowsAsync<ArgumentException>(
        () => connection.SetRemoteDescriptionAsync(
            new RTCSessionDescription(RTCSdpType.PrAnswer, "v=0"),
            TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task SetRemoteDescription_WhenTheTypeIsNotThePeersForTheRole_Throws()
  {
    await using var offerer = new RTCPeerConnection();
    var offer = await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<ArgumentException>(
        () => offerer.SetRemoteDescriptionAsync(offer, TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task TwoConnections_ConnectOnPeerReflexiveLearningWhenTheAnswererSignalsOnlyRefusedCandidates()
  {
    // The obfuscated-candidate shape: the answerer's every candidate is refused by the offerer's
    // parser, so the offerer must conclude ICE purely from a pair learned off the answerer's
    // inbound checks, with credentials supplied by the description alone.
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    await using var offerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    await using var answerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    var forwarded = new ConcurrentQueue<Task>();
    var refusedCandidates = 0;
    offerer.IceCandidateGenerated += candidate => forwarded.Enqueue(answerer.AddIceCandidateAsync(candidate, cancellation.Token));
    answerer.IceCandidateGenerated += _ => Interlocked.Increment(ref refusedCandidates);
    offerer.IceGatheringCompleted += () => forwarded.Enqueue(answerer.AddIceCandidateAsync(null, cancellation.Token));
    answerer.IceGatheringCompleted += () => forwarded.Enqueue(offerer.AddIceCandidateAsync(null, cancellation.Token));

    var offer = await offerer.CreateOfferAsync(cancellation.Token);
    await NegotiateAsync(offerer, answerer, offer, cancellation.Token);

    await WaitForStateAsync(offerer, RTCPeerConnectionState.Connected, cancellation.Token);
    await WaitForStateAsync(answerer, RTCPeerConnectionState.Connected, cancellation.Token);
    Assert.True(Volatile.Read(ref refusedCandidates) > 0, "The answerer never gathered, so the filter proved nothing.");
    await Task.WhenAll(forwarded.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task TwoConnections_ConnectOverLoopbackAndCarryMessagesBothWays()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    await using var offerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    await using var answerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    var offererStates = new ConcurrentQueue<RTCPeerConnectionState>();
    var answererStates = new ConcurrentQueue<RTCPeerConnectionState>();
    var forwarded = new ConcurrentQueue<Task>();
    offerer.ConnectionStateChange += state => offererStates.Enqueue(state);
    answerer.ConnectionStateChange += state => answererStates.Enqueue(state);
    offerer.IceCandidateGenerated += candidate => forwarded.Enqueue(answerer.AddIceCandidateAsync(candidate, cancellation.Token));
    answerer.IceCandidateGenerated += candidate => forwarded.Enqueue(offerer.AddIceCandidateAsync(candidate, cancellation.Token));
    offerer.IceGatheringCompleted += () => forwarded.Enqueue(answerer.AddIceCandidateAsync(null, cancellation.Token));
    answerer.IceGatheringCompleted += () => forwarded.Enqueue(offerer.AddIceCandidateAsync(null, cancellation.Token));

    var offer = await offerer.CreateOfferAsync(cancellation.Token);
    await NegotiateAsync(offerer, answerer, offer, cancellation.Token);

    await WaitForStateAsync(offerer, RTCPeerConnectionState.Connected, cancellation.Token);
    await WaitForStateAsync(answerer, RTCPeerConnectionState.Connected, cancellation.Token);
    _testOutput.WriteLine($"offerer states: {string.Join(", ", offererStates)}; answerer states: {string.Join(", ", answererStates)}");
    Assert.Contains(RTCPeerConnectionState.Connecting, offererStates);
    Assert.Contains(RTCPeerConnectionState.Connected, answererStates);

    var opened = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    answerer.DataChannelReceived += channel => opened.TrySetResult(channel);
    var outbound = await offerer.CreateDataChannelAsync("facade", cancellationToken: cancellation.Token);
    var inbound = await opened.Task.WaitAsync(_wait, cancellation.Token);
    await WaitUntilAsync(
        () => inbound.ReadyState == RTCDataChannelState.Open && outbound.ReadyState == RTCDataChannelState.Open,
        cancellation.Token);

    var atInbound = new TaskCompletionSource<RTCDataChannelMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    inbound.MessageReceived += message => atInbound.TrySetResult(message);
    outbound.Send("hello facade");
    var inboundMessage = await atInbound.Task.WaitAsync(_wait, cancellation.Token);
    Assert.Equal("hello facade", inboundMessage.GetText());

    var atOutbound = new TaskCompletionSource<RTCDataChannelMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    outbound.MessageReceived += message => atOutbound.TrySetResult(message);
    inbound.Send(new byte[] { 7, 8, 9 });
    var outboundMessage = await atOutbound.Task.WaitAsync(_wait, cancellation.Token);
    Assert.Equal([7, 8, 9], outboundMessage.Data.ToArray());

    Assert.Equal(outbound.Id, inbound.Id);
    await Task.WhenAll(forwarded.ToArray());
  }

  private static async Task NegotiateAsync(
      RTCPeerConnection offerer,
      RTCPeerConnection answerer,
      RTCSessionDescription offer,
      CancellationToken cancellationToken)
  {
    await answerer.SetRemoteDescriptionAsync(offer, cancellationToken);
    var answer = await answerer.CreateAnswerAsync(cancellationToken);
    await offerer.SetRemoteDescriptionAsync(answer, cancellationToken);
    await offerer.SetLocalDescriptionAsync(offer, cancellationToken);
    await answerer.SetLocalDescriptionAsync(answer, cancellationToken);
  }

  private static async Task WaitForStateAsync(
      RTCPeerConnection connection,
      RTCPeerConnectionState state,
      CancellationToken cancellationToken)
  {
    if (connection.ConnectionState == state)
    {
      return;
    }

    var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    void OnChange(RTCPeerConnectionState next)
    {
      if (next == state)
      {
        reached.TrySetResult();
      }
    }

    connection.ConnectionStateChange += OnChange;
    try
    {
      await reached.Task.WaitAsync(_wait, cancellationToken);
    }
    finally
    {
      connection.ConnectionStateChange -= OnChange;
    }
  }

  private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
  {
    var deadline = DateTimeOffset.UtcNow + _wait;
    while (!condition() && DateTimeOffset.UtcNow < deadline)
    {
      await Task.Delay(20, cancellationToken);
    }

    Assert.True(condition(), "The condition was not met before the timeout.");
  }
}
