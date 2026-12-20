using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Sctp;
using ControlR.WebRtc.Tests.Dtls;

namespace ControlR.WebRtc.Tests.Sctp;

// Two associations over an in-memory datagram channel run the RFC 9260 handshake and carry user
// messages. Each test drops or inspects datagrams at the channel.
public class SctpAssociationTests
{
  private static readonly TimeSpan _retransmissionTimeout = TimeSpan.FromMilliseconds(100);
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Abort_WhenOneSideAborts_TheOtherSideFails()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var rightFailed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Right.Failed += reason => rightFailed.TrySetResult(reason);

    pair.Left.Abort();

    var reason = await rightFailed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Contains("aborted", reason.Message);
    Assert.Equal(SctpAssociationState.Closed, pair.Right.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenBothInitChunksCrossWhileBothSidesWait_AnswersEachWithACookie()
  {
    // RFC 9260 section 5.2.1 has an endpoint in COOKIE WAIT answer the peer's INIT with a cookie
    // and keep its own setup running. Holding both INIT chunks until both endpoints are waiting
    // makes the collision certain, which losing them does not.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    using var leftDatagrams = new GatedDatagramTransport(leftChannel);
    using var rightDatagrams = new GatedDatagramTransport(rightChannel);
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    var connecting = Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));

    await WaitUntilAsync(
        () => left.State == SctpAssociationState.CookieWait && right.State == SctpAssociationState.CookieWait,
        _wait);
    leftDatagrams.Open();
    rightDatagrams.Open();
    await connecting;

    Assert.Equal(SctpAssociationState.Established, left.State);
    Assert.Equal(SctpAssociationState.Established, right.State);
    Assert.Contains(leftChannel.Sent, packet => ContainsChunk(packet, SctpChunkType.InitAcknowledgement));
    Assert.Contains(rightChannel.Sent, packet => ContainsChunk(packet, SctpChunkType.InitAcknowledgement));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenBothSidesOpenAtOnce_Establishes()
  {
    // Both endpoints open actively, as RFC 8841 section 9.3 requires. Which side answers the
    // peer's INIT depends on whether the INIT arrives before or after that endpoint entered
    // COOKIE WAIT, so only the outcome is asserted here. The collision itself is pinned by the
    // test that loses both INIT chunks.
    await using var pair = TestPair.Create(_retransmissionTimeout);

    await pair.ConnectAsync();

    Assert.Equal(SctpAssociationState.Established, pair.Left.State);
    Assert.Equal(SctpAssociationState.Established, pair.Right.State);
    Assert.Contains(pair.LeftChannel.Sent, packet => ContainsChunk(packet, SctpChunkType.Init));
    Assert.Contains(pair.RightChannel.Sent, packet => ContainsChunk(packet, SctpChunkType.Init));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheFirstInitIsLost_RetransmitsItAndEstablishes()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    pair.LeftChannel.Drop = _ => pair.LeftChannel.Dropped == 0;

    await pair.ConnectAsync();

    Assert.Equal(1, pair.LeftChannel.Dropped);
    Assert.Equal(SctpAssociationState.Established, pair.Left.State);
    Assert.Equal(SctpAssociationState.Established, pair.Right.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenThePeerNeverAnswers_FailsTheSetup()
  {
    await using var pair = TestPair.Create(TimeSpan.FromMilliseconds(10));
    pair.LeftChannel.Drop = _ => true;
    pair.RightChannel.Drop = _ => true;
    var rightConnecting = pair.Right.ConnectAsync(TestContext.Current.CancellationToken);

    var exception = await Assert.ThrowsAsync<SctpException>(
        () => pair.Left.ConnectAsync(TestContext.Current.CancellationToken));

    Assert.Contains("did not answer", exception.Message);
    Assert.Equal(SctpAssociationState.Closed, pair.Left.State);
    await Assert.ThrowsAsync<SctpException>(() => rightConnecting);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenADataChunkCarriesNoUserData_AbortsTheAssociation()
  {
    // RFC 9260 section 6.2 answers a DATA chunk whose length is 16 with an ABORT.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var rightFailed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Right.Failed += reason => rightFailed.TrySetResult(reason);
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpDataChunk.HeaderLength];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, ReadInitiateTag(pair.RightChannel));
    SctpDataChunk.Encode(packet.AsSpan(length), 1, 0, 0, 53, [], true, true, false);
    SctpPacketCodec.WriteChecksum(packet);
    pair.RightChannel.Inject(packet);

    var reason = await rightFailed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Contains("no user data", reason.Message);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAForwardTsnArrives_DeliversTheMessageBehindTheAbandonedOne()
  {
    // RFC 3758 section 3.6 moves the cumulative point to the value the FORWARD TSN carried and
    // releases the stream sequence numbers it lists.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var tag = ReadInitiateTag(pair.RightChannel);
    var initialTsn = ReadInitialTsn(pair.LeftChannel);

    // The chunks below were injected, so the acknowledgements they provoke name a TSN the peer
    // never sent and would end the association if they reached it.
    pair.RightChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.SelectiveAcknowledgement);

    // The message that owns the first TSN never arrives, so the second one waits behind it.
    InjectData(pair.RightChannel, tag, initialTsn + 1, 0, 1, [9]);
    Assert.Empty(received);

    InjectForwardTsn(pair.RightChannel, tag, initialTsn, [(0, 0)]);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(new byte[] { 9 }, received.Single().Payload.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAForwardTsnNamesAStreamOutsideTheSignaledCount_IgnoresTheIdentifier()
  {
    // RFC 3758 section 3.6 has the receiver silently ignore identifiers outside the streams it knows,
    // which keeps a peer from growing the stream table with names it never opens.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var tag = ReadInitiateTag(pair.RightChannel);
    var initialTsn = ReadInitialTsn(pair.LeftChannel);
    pair.RightChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.SelectiveAcknowledgement);

    // Both sides signaled 65535 outbound streams, so identifier 65535 is the one just outside them.
    InjectForwardTsn(pair.RightChannel, tag, initialTsn, [(ushort.MaxValue, (ushort)3)]);
    await WaitUntilAsync(
        () => pair.RightChannel.Sent.Any(packet => ContainsChunk(packet, SctpChunkType.SelectiveAcknowledgement)),
        _wait);

    var streams = (IDictionary)typeof(SctpAssociation)
        .GetField("_streams", BindingFlags.NonPublic | BindingFlags.Instance)!
        .GetValue(pair.Right)!;
    Assert.DoesNotContain(ushort.MaxValue, streams.Keys.Cast<ushort>());
    Assert.Equal(SctpAssociationState.Established, pair.Right.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAHeartbeatCarriesALargeInformationField_EchoesItAndKeepsTheAssociation()
  {
    // RFC 9260 section 8.3 copies the information field into the answer, so an answer longer than
    // the packets this endpoint sends must not end the association.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Right.Failed += reason => failed.TrySetResult(reason);
    var information = new byte[1200];
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpPacketCodec.ChunkHeaderLength + information.Length];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, ReadInitiateTag(pair.RightChannel));
    length += SctpPacketCodec.WriteChunk(packet.AsSpan(length), SctpChunkType.Heartbeat, 0, information);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));

    pair.RightChannel.Inject(packet);

    await WaitUntilAsync(
        () => pair.RightChannel.Sent.Any(sent => ContainsChunk(sent, SctpChunkType.HeartbeatAcknowledgement)),
        _wait);
    Assert.False(failed.Task.IsCompleted);
    Assert.Equal(SctpAssociationState.Established, pair.Right.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAnInitCarriesAKnownParameterAndAnUnknownOne_ReportsOnlyTheUnknownOne()
  {
    // RFC 9260 section 3.2.1 Table 3 decides an action only for a type the processing endpoint does
    // not recognize, so the Forward TSN support this stack reads must not come back quoted in an
    // Unrecognized Parameter.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var parameters = new byte[24];
    var length = SctpParameterCodec.Write(parameters, SctpParameterType.ForwardTsnSupported, []);
    length += SctpParameterCodec.Write(parameters.AsSpan(length), (SctpParameterType)0xC001, [7]);

    InjectInit(pair.RightChannel, 0x1234, parameters.AsSpan(0, length));

    await WaitUntilAsync(
        () => pair.RightChannel.Sent.Any(sent => QuotedParameterTypes(sent).Count > 0),
        _wait);
    var quoted = pair.RightChannel.Sent.SelectMany(QuotedParameterTypes).ToList();
    Assert.Contains((ushort)0xC001, quoted);
    Assert.DoesNotContain((ushort)49152, quoted);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAPacketCarriesABadChecksum_IgnoresIt()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpDataChunk.HeaderLength + 4];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, 1);
    length += SctpDataChunk.Encode(packet.AsSpan(length), 1, 0, 0, 53, [1, 2, 3, 4], true, true, false);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));
    packet[^1] ^= 0xFF;

    pair.RightChannel.Inject(packet);
    await Task.Delay(200, TestContext.Current.CancellationToken);

    Assert.Empty(received);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAPacketCarriesAForeignVerificationTag_IgnoresIt()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpDataChunk.HeaderLength + 4];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, 0xDEADBEEF);
    length += SctpDataChunk.Encode(packet.AsSpan(length), 1, 0, 0, 53, [1, 2, 3, 4], true, true, false);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));

    pair.RightChannel.Inject(packet);
    await Task.Delay(200, TestContext.Current.CancellationToken);

    Assert.Empty(received);
    Assert.Equal(SctpAssociationState.Established, pair.Right.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenASackAcknowledgesATsnThatWasNotSent_AbortsTheAssociation()
  {
    // RFC 9260 section 12.4 has the endpoint abort on a SACK that acknowledges a TSN it has not
    // sent. Taken as it reads, the SACK drops data the peer never received, and every
    // acknowledgement the peer sends afterwards falls below the point it set and is ignored.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var leftFailed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Left.Failed += reason => leftFailed.TrySetResult(reason);
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data);
    pair.Left.Send(0, 53, new byte[] { 7, 7, 7 }, true);

    InjectSack(pair.LeftChannel, ReadInitiateTag(pair.LeftChannel), ReadInitialTsn(pair.LeftChannel) + 1, []);

    var reason = await leftFailed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Contains("never sent", reason.Message);
    Assert.Contains(pair.LeftChannel.Sent, packet => ContainsChunk(packet, SctpChunkType.Abort));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenASackGapBlockCoversATsnThatWasNotSent_AbortsTheAssociation()
  {
    // A gap block marks every chunk in its range as received, so one that reaches a chunk still
    // waiting for the congestion window keeps that chunk from ever going out.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var leftFailed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Left.Failed += reason => leftFailed.TrySetResult(reason);
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data);

    // RFC 9260 section 7.2.1 starts the congestion window at four packets, so a large message
    // leaves everything past its fourth chunk queued.
    pair.Left.Send(0, 53, new byte[100_000], true);

    InjectSack(
        pair.LeftChannel,
        ReadInitiateTag(pair.LeftChannel),
        ReadInitialTsn(pair.LeftChannel) - 1,
        [new SctpGapAckBlock(50, 50)]);

    var reason = await leftFailed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Contains("never sent", reason.Message);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenAShutdownAcknowledgesATsnThatWasNotSent_AbortsTheAssociation()
  {
    // RFC 9260 section 9.2 has the receiver apply a SHUTDOWN's cumulative point before it
    // answers, so the point takes the same check a SACK does.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var leftFailed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Left.Failed += reason => leftFailed.TrySetResult(reason);
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data);
    pair.Left.Send(0, 53, new byte[] { 7, 7, 7 }, true);

    InjectShutdown(pair.LeftChannel, ReadInitiateTag(pair.LeftChannel), ReadInitialTsn(pair.LeftChannel) + 1);

    var reason = await leftFailed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);
    Assert.Contains("never sent", reason.Message);
    Assert.Contains(pair.LeftChannel.Sent, packet => ContainsChunk(packet, SctpChunkType.Abort));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_BeforeTheAssociationIsEstablished_Throws()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);

    Assert.Throws<InvalidOperationException>(() => pair.Left.Send(0, 53, new byte[] { 1 }, true));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenADataChunkIsLost_RetransmitsItAndDeliversTheMessage()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data) && pair.LeftChannel.Dropped == 0;

    pair.Left.Send(0, 53, new byte[] { 7, 7, 7 }, true);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(new byte[] { 7, 7, 7 }, received.Single().Payload.ToArray());
    Assert.Equal(1, pair.LeftChannel.Dropped);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenAForwardTsnIsLostAndNothingElseIsOutstanding_SendsItAgain()
  {
    // RFC 3758 section 3.5 rule C5 keeps a retransmission timer running while a FORWARD TSN is
    // out, so an acknowledgement that arrives after a lost forward must not stop the retry.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    var heldSacks = new List<byte[]>();
    var holdSacks = false;
    var dropData = false;
    var forwards = 0;
    using var leftDatagrams = new InterceptingDatagramTransport(leftChannel, packet =>
    {
      if (dropData && ContainsChunk(packet, SctpChunkType.Data))
      {
        return null;
      }

      if (ContainsChunk(packet, SctpChunkType.ForwardTsn))
      {
        forwards++;
        return forwards == 1 ? null : packet;
      }

      return packet;
    });
    using var rightDatagrams = new InterceptingDatagramTransport(rightChannel, packet =>
    {
      if (holdSacks && ContainsChunk(packet, SctpChunkType.SelectiveAcknowledgement))
      {
        heldSacks.Add(packet);
        return null;
      }

      return packet;
    });
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    await Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    right.MessageReceived += message => received.Enqueue(message);

    // The first message reaches the peer, whose acknowledgement is held. Both messages then run
    // out of their lifetime, which leaves the queue empty behind the forward.
    holdSacks = true;
    left.Send(0, 53, new byte[] { 1 }, true, new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(300) });
    await WaitUntilAsync(() => received.Count == 1, _wait);
    dropData = true;
    left.Send(0, 53, new byte[] { 2 }, true, new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(50) });
    await WaitUntilAsync(() => forwards >= 1, _wait);

    holdSacks = false;
    foreach (var sack in heldSacks)
    {
      leftChannel.Inject(sack);
    }

    await WaitUntilAsync(() => forwards >= 2, _wait);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenAForwardTsnIsLost_SendsItAgainSoTheReceiverStopsWaiting()
  {
    // RFC 3758 section 3.5 rule A5 retries a FORWARD TSN the peer has not caught up with. A lost
    // forward would leave the receiver waiting for chunks the sender will never send again.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var dataPackets = 0;
    var forwards = 0;
    pair.LeftChannel.Drop = packet =>
    {
      if (ContainsChunk(packet, SctpChunkType.Data))
      {
        dataPackets++;
        return dataPackets == 1;
      }

      if (ContainsChunk(packet, SctpChunkType.ForwardTsn))
      {
        forwards++;
        return forwards == 1;
      }

      return false;
    };

    pair.Left.Send(0, 53, new byte[] { 1 }, true, new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(50) });
    pair.Left.Send(0, 53, new byte[] { 2 }, true);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(new byte[] { 2 }, received.Single().Payload.ToArray());
    Assert.True(forwards >= 2, "The lost forward was never sent again.");
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenAMessageIsLargerThanOneChunk_FragmentsAndReassemblesIt()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout, maximumPacketLength: 300);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var payload = new byte[4096];
    Random.Shared.NextBytes(payload);

    pair.Left.Send(0, 53, payload, true);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(payload, received.Single().Payload.ToArray());
    Assert.True(pair.LeftChannel.Sent.Count(packet => ContainsChunk(packet, SctpChunkType.Data)) > 1);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenAMessageOutlivesItsLifetime_AbandonsItAndForwardsTheTsn()
  {
    // RFC 3758 section 4.1 rule TR4 abandons a message whose lifetime ran out before it would go
    // out again, and section 3.5 rule C3 tells the peer with a FORWARD TSN.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data);

    pair.Left.Send(0, 53, new byte[] { 1 }, true, new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(50) });

    await WaitUntilAsync(
        () => pair.LeftChannel.Sent.Any(packet => ContainsChunk(packet, SctpChunkType.ForwardTsn)),
        _wait);
    Assert.Equal(1, pair.LeftChannel.Sent.Count(packet => ContainsChunk(packet, SctpChunkType.Data)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenAWindowProbeIsLost_ProbesAgainUntilTheWindowReopens()
  {
    // RFC 9260 section 6.1 requires zero window probing so that a lost SACK which reopened the
    // window cannot stall the association for good.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    var closeWindow = true;
    var dataPackets = 0;
    var droppedProbe = false;
    using var leftDatagrams = new InterceptingDatagramTransport(leftChannel, packet =>
    {
      if (droppedProbe || !ContainsChunk(packet, SctpChunkType.Data))
      {
        return packet;
      }

      dataPackets++;
      if (dataPackets != 2)
      {
        return packet;
      }

      droppedProbe = true;
      return null;
    });
    using var rightDatagrams = new InterceptingDatagramTransport(rightChannel, packet =>
    {
      return closeWindow ? CloseWindowInSack(packet) : packet;
    });
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    await Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    right.MessageReceived += message => received.Enqueue(message);

    left.Send(0, 53, new byte[] { 1 }, true);
    await WaitUntilAsync(() => received.Count == 1, _wait);
    left.Send(0, 53, new byte[] { 2 }, true);
    left.Send(0, 53, new byte[] { 3 }, true);
    await WaitUntilAsync(() => droppedProbe, _wait);

    closeWindow = false;

    await WaitUntilAsync(() => received.Count == 3, _wait);
    Assert.Equal([1, 2, 3], received.Select(message => message.Payload.Span[0]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenAWindowProbeWouldExceedTheRetransmissionLimit_AbandonsTheMessage()
  {
    // RFC 7496 section 3.1 counts a probe that goes out again as a retransmission, so a probe must
    // not keep a message alive past its limit. The peer's window closes after the first message,
    // which leaves the second one to the zero window probe of RFC 9260 section 6.1 rule A.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    var droppedData = 0;
    var dropData = false;
    using var leftDatagrams = new InterceptingDatagramTransport(leftChannel, packet =>
    {
      if (!dropData || !ContainsChunk(packet, SctpChunkType.Data))
      {
        return packet;
      }

      droppedData++;
      return null;
    });
    using var rightDatagrams = new InterceptingDatagramTransport(rightChannel, CloseWindowInSack);
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    await Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));
    right.MessageReceived += message => received.Enqueue(message);

    left.Send(0, 53, new byte[] { 1 }, true);
    await WaitUntilAsync(() => received.Count == 1, _wait);

    dropData = true;
    left.Send(0, 53, new byte[] { 2 }, true, new SctpReliabilityPolicy { MaximumRetransmissions = 1 });

    await WaitUntilAsync(
        () => leftChannel.Sent.Any(packet => ContainsChunk(packet, SctpChunkType.ForwardTsn)),
        _wait);
    Assert.True(droppedData <= 2, $"The message went out {droppedData} times against a limit of one retransmission.");
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenManyMessagesAreQueued_KeepsTheirOrderOnOneStream()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);

    for (var index = 0; index < 200; index++)
    {
      pair.Left.Send(0, 53, new byte[] { (byte)index }, true);
    }

    await WaitUntilAsync(() => received.Count == 200, _wait);
    Assert.Equal(Enumerable.Range(0, 200).Select(index => (byte)index), received.Select(message => message.Payload.Span[0]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheAssociationIsEstablished_CarriesMessagesBothWays()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var leftReceived = new ConcurrentQueue<SctpReceivedMessage>();
    var rightReceived = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Left.MessageReceived += message => leftReceived.Enqueue(message);
    pair.Right.MessageReceived += message => rightReceived.Enqueue(message);

    pair.Left.Send(0, 53, new byte[] { 1, 2, 3 }, true);
    pair.Left.Send(0, 51, new byte[] { 4, 5 }, true);
    pair.Right.Send(0, 53, new byte[] { 9 }, true);

    await WaitUntilAsync(() => leftReceived.Count == 1 && rightReceived.Count == 2, _wait);
    Assert.Equal(new byte[] { 9 }, leftReceived.Single().Payload.ToArray());
    Assert.Equal([new byte[] { 1, 2, 3 }, new byte[] { 4, 5 }], rightReceived.Select(message => message.Payload.ToArray()));
    Assert.Equal([53u, 51u], rightReceived.Select(message => message.PayloadProtocolIdentifier));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheCallerReusesItsBuffer_SendsTheBytesThatWereHandedToSend()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var buffer = new byte[8192];
    Array.Fill(buffer, (byte)0xAA);

    pair.Left.Send(0, 53, buffer, true);
    Array.Fill(buffer, (byte)0xBB);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.All(received.Single().Payload.ToArray(), value => Assert.Equal(0xAA, value));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheForwardThatAbandonedAStreamIsLost_TheMessageQueuedBehindItStillArrives()
  {
    // RFC 3758 section 3.6 examines only the streams a FORWARD TSN lists, so a stream the peer has
    // not been told about has to ride along in every later forward until the peer catches up.
    await using var pair = TestPair.Create(TimeSpan.FromMilliseconds(500));
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    var forwards = 0;
    pair.LeftChannel.Drop = packet =>
    {
      if (ContainsChunk(packet, SctpChunkType.ForwardTsn))
      {
        forwards++;
        return forwards == 1;
      }

      return DataChunkMarkers(packet) is [1] or [3];
    };

    // The two timed messages own the first TSN of their stream and never reach the peer, so each
    // stream is left with a reliable message queued behind a hole. The forward that abandons the
    // first one is lost, and the second one replaces it.
    pair.Left.Send(0, 53, new byte[] { 1 }, true, new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(50) });
    await Task.Delay(30, TestContext.Current.CancellationToken);
    pair.Left.Send(1, 53, new byte[] { 2 }, true);
    await Task.Delay(30, TestContext.Current.CancellationToken);
    pair.Left.Send(2, 53, new byte[] { 3 }, true, new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(50) });
    await Task.Delay(30, TestContext.Current.CancellationToken);
    pair.Left.Send(0, 53, new byte[] { 4 }, true);

    await WaitUntilAsync(
        () => received.Any(message => message.StreamId == 0 && message.Payload.Span[0] == 4),
        _wait);
    Assert.True(forwards >= 2, "The forward that replaced the lost one was never sent.");
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheMessageIsEmpty_Throws()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();

    Assert.Throws<ArgumentException>(() => pair.Left.Send(0, 53, ReadOnlyMemory<byte>.Empty, true));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenThePeerAcknowledgesTheData_AdaptsTheRetransmissionTimeoutToTheRoundTrip()
  {
    // RFC 9260 section 6.3.1 rule C2 takes the first measurement as SRTT and half of it as RTTVAR,
    // so a round trip of about 400 milliseconds lifts the timeout above RTO.Min. The datagram
    // channel delays each way by 200 milliseconds to make that round trip.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    using var leftDatagrams = new DelayedDatagramTransport(leftChannel, TimeSpan.FromMilliseconds(200));
    using var rightDatagrams = new DelayedDatagramTransport(rightChannel, TimeSpan.FromMilliseconds(200));
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    await Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));
    var before = left.RetransmissionTimeout;

    left.Send(0, 53, new byte[] { 1 }, true);

    await WaitUntilAsync(() => left.RetransmissionTimeout > before, _wait);
    Assert.True(left.RetransmissionTimeout > TimeSpan.FromSeconds(1), "The timeout stayed at RTO.Min.");
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheProbeIsTheLastQueuedChunk_ProbesAgainAfterItIsLost()
  {
    // RFC 9260 section 6.1 requires zero window probing so that a lost SACK which reopened the
    // window cannot stall the association for good. The probe here is the last chunk queued, so
    // nothing else would ever send it again.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    var closeWindow = true;
    var dataPackets = 0;
    var droppedProbe = false;
    using var leftDatagrams = new InterceptingDatagramTransport(leftChannel, packet =>
    {
      if (droppedProbe || !ContainsChunk(packet, SctpChunkType.Data))
      {
        return packet;
      }

      dataPackets++;
      if (dataPackets != 2)
      {
        return packet;
      }

      droppedProbe = true;
      return null;
    });
    using var rightDatagrams = new InterceptingDatagramTransport(rightChannel, packet =>
    {
      return closeWindow ? CloseWindowInSack(packet) : packet;
    });
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    await Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    right.MessageReceived += message => received.Enqueue(message);

    left.Send(0, 53, new byte[] { 1 }, true);
    await WaitUntilAsync(() => received.Count == 1, _wait);
    left.Send(0, 53, new byte[] { 2 }, true);
    await WaitUntilAsync(() => droppedProbe, _wait);

    closeWindow = false;

    await WaitUntilAsync(() => received.Count == 2, _wait);
    Assert.Equal([1, 2], received.Select(message => message.Payload.Span[0]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheRetransmissionLimitIsTwo_RetransmitsTwiceAndThenAbandons()
  {
    // RFC 7496 section 3.1 abandons a message once a retransmission would exceed the limit.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data);

    pair.Left.Send(0, 53, new byte[] { 1 }, true, new SctpReliabilityPolicy { MaximumRetransmissions = 2 });

    await WaitUntilAsync(
        () => pair.LeftChannel.Sent.Any(packet => ContainsChunk(packet, SctpChunkType.ForwardTsn)),
        _wait);
    Assert.Equal(3, pair.LeftChannel.Sent.Count(packet => ContainsChunk(packet, SctpChunkType.Data)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheRetransmissionLimitIsZero_AbandonsTheMessageAtTheFirstTimeout()
  {
    // RFC 7496 section 3.1 lets a limit of zero give the UDP-like service that never retransmits.
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    pair.LeftChannel.Drop = packet => ContainsChunk(packet, SctpChunkType.Data);

    pair.Left.Send(0, 53, new byte[] { 1 }, true, new SctpReliabilityPolicy { MaximumRetransmissions = 0 });

    await WaitUntilAsync(
        () => pair.LeftChannel.Sent.Any(packet => ContainsChunk(packet, SctpChunkType.ForwardTsn)),
        _wait);
    Assert.Equal(1, pair.LeftChannel.Sent.Count(packet => ContainsChunk(packet, SctpChunkType.Data)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_WhenTheStreamIdentifierIsOutsideTheNegotiatedRange_Throws()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();

    Assert.Throws<ArgumentOutOfRangeException>(() => pair.Left.Send(65535, 53, new byte[] { 1 }, true));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ShutdownAsync_WhenDataIsStillQueued_DeliversItBeforeTheShutdown()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    pair.Right.MessageReceived += message => received.Enqueue(message);
    pair.Left.Send(0, 53, new byte[] { 5 }, true);

    await pair.Left.ShutdownAsync(TestContext.Current.CancellationToken);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(new byte[] { 5 }, received.Single().Payload.ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ShutdownAsync_WhenOneSideShutsDown_BothSidesEndTheAssociation()
  {
    await using var pair = TestPair.Create(_retransmissionTimeout);
    await pair.ConnectAsync();
    var rightClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    pair.Right.Closed += () => rightClosed.TrySetResult();

    await pair.Left.ShutdownAsync(TestContext.Current.CancellationToken);
    await rightClosed.Task.WaitAsync(_wait, TestContext.Current.CancellationToken);

    Assert.Equal(SctpAssociationState.Closed, pair.Left.State);
    Assert.Equal(SctpAssociationState.Closed, pair.Right.State);
  }

  // Rewrites the a_rwnd of every SACK to zero, which is what a receiver that cannot take more data
  // looks like on the wire.
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ShutdownAsync_WhenThePeerWindowClosedWhileDataQueues_KeepsProbingAndCompletes()
  {
    // RFC 9260 section 9.2 requires a SHUTDOWN-PENDING endpoint to keep transmitting all outstanding
    // data, and a zero peer window makes that transmission the zero window probe of section 6.1 rule A.
    // Gating the probe on ESTABLISHED alone deadlocks the drain.
    var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
    var closeWindow = true;
    using var leftDatagrams = new InterceptingDatagramTransport(leftChannel, packet => packet);
    using var rightDatagrams = new InterceptingDatagramTransport(rightChannel, packet => closeWindow ? CloseWindowInSack(packet) : packet);
    await using var left = new SctpAssociation(leftDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    await using var right = new SctpAssociation(rightDatagrams, 5000, 5000, 1100, 1024 * 1024, _retransmissionTimeout);
    var token = TestContext.Current.CancellationToken;
    await Task.WhenAll(left.ConnectAsync(token), right.ConnectAsync(token));
    var received = new ConcurrentQueue<SctpReceivedMessage>();
    right.MessageReceived += message => received.Enqueue(message);

    left.Send(0, 53, new byte[] { 1 }, true);
    await WaitUntilAsync(() => received.Count == 1, _wait);

    // The zero window closed with the acknowledgement of the first message, so the second one queues.
    left.Send(0, 53, new byte[] { 2 }, true);
    var draining = left.ShutdownAsync(token);

    // The probe has to go out while the association drains in SHUTDOWN-PENDING.
    await WaitUntilAsync(
        () => leftChannel.Sent.Count(packet => ContainsChunk(packet, SctpChunkType.Data)) >= 2,
        _wait);

    closeWindow = false;
    await draining.WaitAsync(_wait, token);
    await WaitUntilAsync(() => received.Count == 2, _wait);
    Assert.Equal([1, 2], received.Select(message => message.Payload.Span[0]));
  }

  private static byte[] CloseWindowInSack(byte[] packet)
  {
    if (!SctpPacketCodec.TryRead(packet, out var read))
    {
      return packet;
    }

    var copy = packet.ToArray();
    var offset = SctpPacketCodec.HeaderLength;
    var remaining = read.Chunks;
    while (!remaining.IsEmpty && SctpPacketCodec.TryReadChunk(remaining, out var chunk, out var consumed))
    {
      if (chunk.Type == SctpChunkType.SelectiveAcknowledgement && chunk.Value.Length >= SctpSackChunk.FixedValueLength)
      {
        // The a_rwnd follows the four byte cumulative point inside the chunk value.
        BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(offset + SctpPacketCodec.ChunkHeaderLength + 4), 0);
      }

      offset += consumed;
      remaining = remaining[consumed..];
    }

    SctpPacketCodec.WriteChecksum(copy);
    return copy;
  }

  private static bool ContainsChunk(byte[] packet, SctpChunkType type)
  {
    if (!SctpPacketCodec.TryRead(packet, out var read))
    {
      return false;
    }

    var remaining = read.Chunks;
    while (!remaining.IsEmpty && SctpPacketCodec.TryReadChunk(remaining, out var chunk, out var consumed))
    {
      if (chunk.Type == type)
      {
        return true;
      }

      remaining = remaining[consumed..];
    }

    return false;
  }

  // The first payload byte of each DATA chunk a datagram carries, so a test can drop one message.
  private static byte[] DataChunkMarkers(byte[] packet)
  {
    if (!SctpPacketCodec.TryRead(packet, out var read))
    {
      return [];
    }

    var markers = new List<byte>();
    var remaining = read.Chunks;
    while (!remaining.IsEmpty && SctpPacketCodec.TryReadChunk(remaining, out var chunk, out var consumed))
    {
      if (chunk.Type == SctpChunkType.Data && SctpDataChunk.TryParse(chunk, out var data) && !data.Payload.IsEmpty)
      {
        markers.Add(data.Payload.Span[0]);
      }

      remaining = remaining[consumed..];
    }

    return [.. markers];
  }

  // Hands one DATA chunk to an association as if its peer had sent it.
  private static void InjectData(PipeDatagramTransport channel, uint tag, uint tsn, ushort streamId, ushort ssn, byte[] payload)
  {
    var chunkLength = SctpPacketCodec.PaddedLength(SctpDataChunk.HeaderLength + payload.Length);
    var packet = new byte[SctpPacketCodec.HeaderLength + chunkLength];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, tag);
    length += SctpDataChunk.Encode(packet.AsSpan(length), tsn, streamId, ssn, 53, payload, true, true, false);
    SctpPacketCodec.WriteChecksum(packet);
    channel.Inject(packet);
  }

  // Hands one FORWARD TSN chunk to an association as if its peer had sent it.
  private static void InjectForwardTsn(
      PipeDatagramTransport channel,
      uint tag,
      uint newCumulativeTsn,
      (ushort StreamId, ushort StreamSequenceNumber)[] streams)
  {
    var valueLength = SctpForwardTsnChunk.FixedValueLength + (streams.Length * SctpForwardTsnChunk.StreamEntryLength);
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpPacketCodec.PaddedLength(SctpPacketCodec.ChunkHeaderLength + valueLength)];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, tag);
    length += SctpForwardTsnChunk.Encode(packet.AsSpan(length), newCumulativeTsn, streams);
    SctpPacketCodec.WriteChecksum(packet);
    channel.Inject(packet);
  }

  // Hands one INIT chunk to an association as if its peer had sent it. RFC 9260 section 8.5.1 rule
  // A gives an INIT a zero verification tag and a packet to itself.
  private static void InjectInit(PipeDatagramTransport channel, uint initiateTag, ReadOnlySpan<byte> parameters)
  {
    var chunkLength = SctpPacketCodec.PaddedLength(
        SctpPacketCodec.ChunkHeaderLength + SctpInitChunk.FixedValueLength + parameters.Length);
    var packet = new byte[SctpPacketCodec.HeaderLength + chunkLength];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, 0);
    length += SctpInitChunk.Encode(packet.AsSpan(length), SctpChunkType.Init, initiateTag, 65536, 65535, 65535, 1, parameters);
    SctpPacketCodec.WriteChecksum(packet);
    channel.Inject(packet);
  }

  // Hands one SACK chunk to an association as if its peer had sent it.
  private static void InjectSack(PipeDatagramTransport channel, uint tag, uint cumulativeTsnAck, SctpGapAckBlock[] gapAckBlocks)
  {
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpPacketCodec.ChunkHeaderLength + SctpSackChunk.FixedValueLength + (gapAckBlocks.Length * 4)];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, tag);
    length += SctpSackChunk.Encode(packet.AsSpan(length), cumulativeTsnAck, 1500, gapAckBlocks, []);
    SctpPacketCodec.WriteChecksum(packet);
    channel.Inject(packet);
  }

  // Hands one SHUTDOWN chunk to an association as if its peer had sent it.
  private static void InjectShutdown(PipeDatagramTransport channel, uint tag, uint cumulativeTsnAck)
  {
    var packet = new byte[SctpPacketCodec.HeaderLength + SctpPacketCodec.ChunkHeaderLength + SctpShutdownChunk.ValueLength];
    var length = SctpPacketCodec.WriteHeader(packet, 5000, 5000, tag);
    length += SctpShutdownChunk.Encode(packet.AsSpan(length), cumulativeTsnAck);
    SctpPacketCodec.WriteChecksum(packet);
    channel.Inject(packet);
  }

  // The parameter types an INIT ACK quotes inside its Unrecognized Parameters.
  private static List<ushort> QuotedParameterTypes(byte[] packet)
  {
    var types = new List<ushort>();
    if (!SctpPacketCodec.TryRead(packet, out var read))
    {
      return types;
    }

    var chunks = read.Chunks;
    while (!chunks.IsEmpty && SctpPacketCodec.TryReadChunk(chunks, out var chunk, out var chunkConsumed))
    {
      chunks = chunks[chunkConsumed..];
      if (chunk.Type != SctpChunkType.InitAcknowledgement || !SctpInitChunk.TryParse(chunk, out var init))
      {
        continue;
      }

      var remaining = init.Parameters;
      while (!remaining.IsEmpty && SctpParameterCodec.TryRead(remaining, out var parameter, out var consumed))
      {
        remaining = remaining[consumed..];
        if (parameter.Type == SctpParameterType.UnrecognizedParameter
            && SctpParameterCodec.TryRead(parameter.Value, out var quoted, out _))
        {
          types.Add((ushort)quoted.Type);
        }
      }
    }

    return types;
  }

  // The first TSN an association sends is the initial TSN of its own INIT, which the handshake put
  // on the wire.
  private static uint ReadInitialTsn(PipeDatagramTransport channel)
  {
    foreach (var packet in channel.Sent)
    {
      if (!SctpPacketCodec.TryRead(packet, out var read))
      {
        continue;
      }

      var remaining = read.Chunks;
      while (!remaining.IsEmpty && SctpPacketCodec.TryReadChunk(remaining, out var chunk, out var consumed))
      {
        remaining = remaining[consumed..];
        if (chunk.Type == SctpChunkType.Init && SctpInitChunk.TryParse(chunk, out var init))
        {
          return init.InitialTsn;
        }
      }
    }

    throw new InvalidOperationException("The association sent no INIT chunk.");
  }

  // The tag an association expects in the packets its peer sends is the initiate tag of its own
  // INIT, which the handshake put on the wire.
  private static uint ReadInitiateTag(PipeDatagramTransport channel)
  {
    foreach (var packet in channel.Sent)
    {
      if (!SctpPacketCodec.TryRead(packet, out var read))
      {
        continue;
      }

      var remaining = read.Chunks;
      while (!remaining.IsEmpty && SctpPacketCodec.TryReadChunk(remaining, out var chunk, out var consumed))
      {
        remaining = remaining[consumed..];
        if (chunk.Type == SctpChunkType.Init && SctpInitChunk.TryParse(chunk, out var init))
        {
          return init.InitiateTag;
        }
      }
    }

    throw new InvalidOperationException("The association sent no INIT chunk.");
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
  {
    var deadline = DateTimeOffset.UtcNow + timeout;
    while (!condition() && DateTimeOffset.UtcNow < deadline)
    {
      await Task.Delay(20, TestContext.Current.CancellationToken);
    }

    Assert.True(condition(), "The condition was not met before the timeout.");
  }

  // Delivers each datagram after a fixed delay, so a test can give the association a round trip
  // time it can measure.
  private sealed class DelayedDatagramTransport : IDtlsDatagramTransport
  {
    private readonly CancellationTokenSource _closed = new();
    private readonly TimeSpan _delay;
    private readonly IDtlsDatagramTransport _inner;

    public DelayedDatagramTransport(IDtlsDatagramTransport inner, TimeSpan delay)
    {
      _inner = inner;
      _delay = delay;
      _inner.DatagramReceived += OnInnerDatagramReceived;
    }

    public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

    public void Dispose()
    {
      _inner.DatagramReceived -= OnInnerDatagramReceived;
      _closed.Cancel();
      _inner.Dispose();
    }

    public void Send(ReadOnlySpan<byte> datagram)
    {
      _inner.Send(datagram);
    }

    private async Task DeliverAsync(byte[] datagram)
    {
      try
      {
        await Task.Delay(_delay, _closed.Token);
        DatagramReceived?.Invoke(datagram);
      }
      catch (OperationCanceledException)
      {
      }
    }

    private void OnInnerDatagramReceived(ReadOnlyMemory<byte> datagram)
    {
      _ = DeliverAsync(datagram.ToArray());
    }
  }

  // Holds the datagrams an association sends until the test opens the gate, so both sides of a
  // collision can be waiting before anything crosses.
  private sealed class GatedDatagramTransport : IDtlsDatagramTransport
  {
    private readonly object _gate = new();
    private readonly List<byte[]> _held = [];
    private readonly IDtlsDatagramTransport _inner;
    private bool _open;

    public GatedDatagramTransport(IDtlsDatagramTransport inner)
    {
      _inner = inner;
      _inner.DatagramReceived += OnInnerDatagramReceived;
    }

    public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

    public void Dispose()
    {
      _inner.DatagramReceived -= OnInnerDatagramReceived;
      _inner.Dispose();
    }

    public void Open()
    {
      byte[][] held;
      lock (_gate)
      {
        _open = true;
        held = [.. _held];
        _held.Clear();
      }

      foreach (var datagram in held)
      {
        _inner.Send(datagram);
      }
    }

    public void Send(ReadOnlySpan<byte> datagram)
    {
      var copy = datagram.ToArray();
      lock (_gate)
      {
        if (!_open)
        {
          _held.Add(copy);
          return;
        }
      }

      _inner.Send(copy);
    }

    private void OnInnerDatagramReceived(ReadOnlyMemory<byte> datagram)
    {
      DatagramReceived?.Invoke(datagram);
    }
  }

  // Lets a test drop or rewrite the datagrams an association sends.
  private sealed class InterceptingDatagramTransport : IDtlsDatagramTransport
  {
    private readonly IDtlsDatagramTransport _inner;
    private readonly Func<byte[], byte[]?> _intercept;

    public InterceptingDatagramTransport(IDtlsDatagramTransport inner, Func<byte[], byte[]?> intercept)
    {
      _inner = inner;
      _intercept = intercept;
      _inner.DatagramReceived += OnInnerDatagramReceived;
    }

    public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

    public void Dispose()
    {
      _inner.DatagramReceived -= OnInnerDatagramReceived;
      _inner.Dispose();
    }

    public void Send(ReadOnlySpan<byte> datagram)
    {
      if (_intercept(datagram.ToArray()) is { } forwarded)
      {
        _inner.Send(forwarded);
      }
    }

    private void OnInnerDatagramReceived(ReadOnlyMemory<byte> datagram)
    {
      DatagramReceived?.Invoke(datagram);
    }
  }
  private sealed class TestPair : IAsyncDisposable
  {
    private TestPair(SctpAssociation left, SctpAssociation right, PipeDatagramTransport leftChannel, PipeDatagramTransport rightChannel)
    {
      Left = left;
      Right = right;
      LeftChannel = leftChannel;
      RightChannel = rightChannel;
    }

    public SctpAssociation Left { get; }

    public PipeDatagramTransport LeftChannel { get; }

    public SctpAssociation Right { get; }

    public PipeDatagramTransport RightChannel { get; }

    public static TestPair Create(TimeSpan? retransmissionTimeout = null, int maximumPacketLength = 1100)
    {
      var (leftChannel, rightChannel) = PipeDatagramTransport.CreatePair();
      var left = new SctpAssociation(leftChannel, 5000, 5000, maximumPacketLength, 1024 * 1024, retransmissionTimeout);
      var right = new SctpAssociation(rightChannel, 5000, 5000, maximumPacketLength, 1024 * 1024, retransmissionTimeout);
      return new TestPair(left, right, leftChannel, rightChannel);
    }

    public async Task ConnectAsync()
    {
      var token = TestContext.Current.CancellationToken;
      await Task.WhenAll(Left.ConnectAsync(token), Right.ConnectAsync(token));
    }

    public async ValueTask DisposeAsync()
    {
      await Left.DisposeAsync();
      await Right.DisposeAsync();
      LeftChannel.Dispose();
      RightChannel.Dispose();
    }
  }
}
