using ControlR.WebRtc.DataChannels;
using ControlR.WebRtc.PeerConnection;
using ControlR.WebRtc.Sdp;
using ControlR.WebRtc.Signaling;

namespace ControlR.WebRtc.Tests.PeerConnection;

public class RTCPeerConnectionTests(ITestOutputHelper testOutput)
{
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(30);
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task AddIceCandidate_WhenTheCandidateArrivesBeforeTheAgent_IsBufferedWithoutThrowing()
  {
    await using var offerer = new RTCPeerConnection();
    await offerer.CreateOfferAsync(TestContext.Current.CancellationToken);

    await offerer.AddIceCandidateAsync(new RTCIceCandidate("garbage", "data", 0, null), TestContext.Current.CancellationToken);
  }

  [Fact]
  public async Task CloseAsync_WhenCalledTwice_CompletesQuietly()
  {
    var connection = new RTCPeerConnection();

    await connection.CloseAsync();
    await connection.CloseAsync();

    Assert.Equal(RTCPeerConnectionState.Closed, connection.ConnectionState);
  }

  [Fact]
  public async Task CreateAnswer_WhenTheOfferIsNotSet_Throws()
  {
    await using var connection = new RTCPeerConnection();

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => connection.CreateAnswerAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateDataChannel_WhenNotConnected_Throws()
  {
    await using var connection = new RTCPeerConnection();

    Assert.Throws<InvalidOperationException>(() => connection.CreateDataChannel("early"));
  }

  [Fact]
  public async Task CreateOffer_WhenCalledTwice_Throws()
  {
    await using var connection = new RTCPeerConnection();
    await connection.CreateOfferAsync(TestContext.Current.CancellationToken);

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => connection.CreateOfferAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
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

  [Fact]
  public async Task SetRemoteDescription_WhenTheTypeCarriesNoSession_Throws()
  {
    await using var connection = new RTCPeerConnection();

    await Assert.ThrowsAsync<ArgumentException>(
        () => connection.SetRemoteDescriptionAsync(
            new RTCSessionDescription(RTCSdpType.PrAnswer, "v=0"),
            TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task TwoConnections_ConnectOverLoopbackAndCarryMessagesBothWays()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    await using var offerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    await using var answerer = new RTCPeerConnection(new RTCConfiguration { IncludeLoopbackCandidates = true });
    var offererStates = new List<RTCPeerConnectionState>();
    var answererStates = new List<RTCPeerConnectionState>();
    offerer.ConnectionStateChange += state => offererStates.Add(state);
    answerer.ConnectionStateChange += state => answererStates.Add(state);
    offerer.IceCandidateGenerated += candidate => _ = answerer.AddIceCandidateAsync(candidate);
    answerer.IceCandidateGenerated += candidate => _ = offerer.AddIceCandidateAsync(candidate);

    var offer = await offerer.CreateOfferAsync(cancellation.Token);
    await NegotiateAsync(offerer, answerer, offer, cancellation.Token);

    await WaitForStateAsync(offerer, RTCPeerConnectionState.Connected, cancellation.Token);
    await WaitForStateAsync(answerer, RTCPeerConnectionState.Connected, cancellation.Token);
    _testOutput.WriteLine($"offerer states: {string.Join(", ", offererStates)}; answerer states: {string.Join(", ", answererStates)}");
    Assert.Contains(RTCPeerConnectionState.Connecting, offererStates);
    Assert.Contains(RTCPeerConnectionState.Connected, answererStates);

    var opened = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    answerer.DataChannelReceived += channel => opened.TrySetResult(channel);
    var outbound = offerer.CreateDataChannel("facade");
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
