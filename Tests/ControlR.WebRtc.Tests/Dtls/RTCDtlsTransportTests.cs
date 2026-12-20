using System.Collections.Concurrent;
using System.Net.Sockets;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Tests.Dtls;

// Two transports over an in-memory datagram channel run the RFC 6347 handshake. Each test
// drops, inspects, or replays datagrams at the channel.
public class RTCDtlsTransportTests
{
  private static readonly TimeSpan _retransmissionInterval = TimeSpan.FromMilliseconds(40);
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_UsesTheCookieExchangeAndNumbersTheRecordsPerRfc6347Section421()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();

    // Retransmission may add datagrams under load, so each message is found by content rather than position.
    var firstHelloRecord = FirstRecord(pair.ClientChannel.Sent.First());
    var firstHello = FirstFragment(firstHelloRecord);
    Assert.Equal(DtlsHandshakeType.ClientHello, firstHello.Type);
    Assert.Equal((ushort)0, firstHello.MessageSequence);
    Assert.Equal(0ul, firstHelloRecord.SequenceNumber);
    Assert.True(DtlsClientHello.TryParse(firstHello.Body.Span, out var firstHelloBody));
    Assert.Empty(firstHelloBody.Cookie);

    // RFC 6347 section 4.2.1 has the reply take the record sequence number of the ClientHello it answers.
    var verifyRecord = FirstRecord(pair.ServerChannel.Sent.First());
    Assert.Equal(DtlsHandshakeType.HelloVerifyRequest, FirstFragment(verifyRecord).Type);
    Assert.Equal((ushort)0, FirstFragment(verifyRecord).MessageSequence);
    Assert.Equal(firstHelloRecord.SequenceNumber, verifyRecord.SequenceNumber);

    // The second ClientHello repeats every other parameter and adds the cookie at message_seq 1.
    var cookieRecord = FirstHandshakeRecord(pair.ClientChannel.Sent, DtlsHandshakeType.ClientHello, 1);
    var cookieHello = FirstFragment(cookieRecord);
    Assert.True(DtlsClientHello.TryParse(cookieHello.Body.Span, out var cookieHelloBody));
    Assert.NotEmpty(cookieHelloBody.Cookie);
    Assert.Equal(firstHelloBody.Random, cookieHelloBody.Random);
    Assert.Equal(firstHelloBody.CipherSuites, cookieHelloBody.CipherSuites);

    // The server numbers its first message with the ClientHello's message_seq and its first record with that ClientHello's record sequence number.
    var serverHelloRecord = FirstHandshakeRecord(pair.ServerChannel.Sent, DtlsHandshakeType.ServerHello, 1);
    Assert.Equal(cookieHello.MessageSequence, FirstFragment(serverHelloRecord).MessageSequence);
    Assert.Equal(cookieRecord.SequenceNumber, serverHelloRecord.SequenceNumber);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenAForgedEpochZeroAlertArrivesBeforeCompletion_DoesNotEndTheHandshake()
  {
    // RFC 6347 section 4.1.2.7: no MAC protects an epoch 0 record, so a forged plaintext alert must
    // not close the association at the sender's choosing while the handshake runs.
    await using var pair = TestPair.Create(handshakeTimeout: _wait);
    var hold = 1;
    pair.ClientChannel.Drop = _ => Volatile.Read(ref hold) == 1;
    var token = TestContext.Current.CancellationToken;
    var serverConnecting = pair.Server.ConnectAsync(token);

    var forged = DtlsRecordCodec.Encode(
        DtlsContentType.Alert,
        0,
        777,
        new DtlsAlert(DtlsAlertLevel.Warning, DtlsAlertDescription.CloseNotify).Encode());
    pair.ServerChannel.Inject(forged);
    Volatile.Write(ref hold, 0);

    var clientConnecting = pair.Client.ConnectAsync(token);
    await Task.WhenAll(clientConnecting, serverConnecting);

    Assert.Equal(RTCDtlsTransportState.Connected, pair.Client.State);
    Assert.Equal(RTCDtlsTransportState.Connected, pair.Server.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenAForgedRecordClaimsTheHighestSequenceNumber_StillCompletes()
  {
    // RFC 6347 section 4.1.2.6 moves its window only for a validated record, and no epoch 0 record is one.
    // A single forged datagram must not shut out the real records that follow it.
    await using var pair = TestPair.Create(handshakeTimeout: TimeSpan.FromSeconds(5));
    var hold = 1;
    pair.ServerChannel.Drop = _ => Volatile.Read(ref hold) == 1;
    var connecting = pair.ConnectAsync();
    await WaitUntilAsync(() => pair.ClientChannel.Sent.Count >= 1, _wait);

    var forged = new byte[DtlsRecordCodec.HeaderLength + DtlsHandshakeCodec.HeaderLength];
    DtlsRecordCodec.WriteHeader(forged, DtlsContentType.Handshake, 0, 0x0000_FFFF_FFFF_FFFF, DtlsHandshakeCodec.HeaderLength);
    _ = DtlsHandshakeCodec.Encode(forged.AsSpan(DtlsRecordCodec.HeaderLength), DtlsHandshakeType.HelloRequest, 0, 0, [], 0);
    pair.ClientChannel.Inject(forged);
    pair.ServerChannel.Inject(forged);
    Volatile.Write(ref hold, 0);

    await connecting;
    Assert.Equal(RTCDtlsTransportState.Connected, pair.Client.State);
    Assert.Equal(RTCDtlsTransportState.Connected, pair.Server.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenBothSidesRun_TheHandshakeCompletesAndEachVerifiesThePeerCertificate()
  {
    await using var pair = TestPair.Create();

    await pair.ConnectAsync();

    Assert.Equal(RTCDtlsTransportState.Connected, pair.Client.State);
    Assert.Equal(RTCDtlsTransportState.Connected, pair.Server.State);
    Assert.Equal(pair.ServerCertificate.Certificate.RawData, pair.Client.RemoteCertificate!.RawData);
    Assert.Equal(pair.ClientCertificate.Certificate.RawData, pair.Server.RemoteCertificate!.RawData);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenCalledTwiceOnOneTransport_Throws()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => pair.Client.ConnectAsync(TestContext.Current.CancellationToken));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenHandshakeMessagesAreFragmentedAcrossRecords_StillCompletes()
  {
    await using var pair = TestPair.Create(maxHandshakeFragmentLength: 16);

    await pair.ConnectAsync();

    // Each Finished verified against the transcript of whole messages, however they were fragmented.
    var certificateFragments = pair.ServerChannel.Sent
        .SelectMany(AllFragments)
        .Where(fragment => fragment.Type == DtlsHandshakeType.Certificate)
        .ToList();
    Assert.True(certificateFragments.Count > 1);
    Assert.All(certificateFragments, fragment => Assert.InRange(fragment.Body.Length, 1, 16));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenNoRemoteFingerprintWasSignaled_FailsTheHandshake()
  {
    await using var pair = TestPair.Create(clientFingerprintOmitted: true);

    var exception = await Assert.ThrowsAsync<DtlsException>(() => pair.ConnectAsync());

    Assert.Contains("No remote fingerprint", exception.Message);
    Assert.Equal(RTCDtlsTransportState.Failed, pair.Client.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheClientFingerprintIsAnotherCertificates_FailsTheHandshakeOnTheServer()
  {
    using var stranger = RTCCertificate.GenerateCertificate();
    await using var pair = TestPair.Create(serverExpectation: stranger.Fingerprint);
    var token = TestContext.Current.CancellationToken;
    var serverConnecting = pair.Server.ConnectAsync(token);
    var clientConnecting = pair.Client.ConnectAsync(token);

    var exception = await Assert.ThrowsAsync<DtlsException>(() => serverConnecting);

    Assert.Contains("does not match the fingerprint", exception.Message);
    Assert.Equal(RTCDtlsTransportState.Failed, pair.Server.State);
    try
    {
      await clientConnecting;
    }
    catch (DtlsException)
    {
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheFinalFlightIsLost_TheServerResendsItWhenTheClientRetransmits()
  {
    await using var pair = TestPair.Create();
    pair.ServerChannel.Drop = datagram => pair.ServerChannel.Dropped == 0 && ContainsRecord(datagram, DtlsContentType.ChangeCipherSpec);

    await pair.ConnectAsync();

    // One final flight was lost, and the server answered the client's retransmission with it. Under load
    // the client may retransmit more than once before that answer arrives, so these are lower bounds.
    Assert.Equal(1, pair.ServerChannel.Dropped);
    Assert.True(CountDatagramsWith(pair.ServerChannel.Sent, DtlsContentType.ChangeCipherSpec) >= 2);
    Assert.True(CountDatagramsWith(pair.ClientChannel.Sent, DtlsContentType.ChangeCipherSpec) >= 2);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheFinishedRecordIsAlteredAndNotRetried_FailsAtTheHandshakeTimeout()
  {
    // RFC 6347 section 4.1.2.1 lets a receiver drop an unauthenticated record without an alert.
    await using var pair = TestPair.Create(handshakeTimeout: TimeSpan.FromMilliseconds(400), retransmissionInterval: TimeSpan.FromSeconds(30));
    pair.ServerChannel.Drop = datagram =>
    {
      if (ContainsRecord(datagram, DtlsContentType.ChangeCipherSpec))
      {
        datagram[^1] ^= 0xFF;
      }

      return false;
    };

    var exception = await Assert.ThrowsAsync<DtlsException>(() => pair.ConnectAsync());

    Assert.Contains("did not complete", exception.Message);
    Assert.Equal(RTCDtlsTransportState.Failed, pair.Client.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheFirstFlightCannotBeSent_FailsTheTransport()
  {
    using var certificate = RTCCertificate.GenerateCertificate();
    using var channel = new RecordingDatagramTransport { SendFailure = new SocketException() };
    await using var client = new RTCDtlsTransport(DtlsRole.Client, certificate, null, channel);

    await Assert.ThrowsAsync<SocketException>(() => client.ConnectAsync(TestContext.Current.CancellationToken));

    // A Connecting transport would leave the caller waiting out the whole handshake timeout.
    Assert.Equal(RTCDtlsTransportState.Failed, client.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheFirstFlightOfEachSideIsLost_RetrievesItByRetransmission()
  {
    await using var pair = TestPair.Create();
    pair.ClientChannel.Drop = _ => pair.ClientChannel.Dropped == 0;
    pair.ServerChannel.Drop = _ => pair.ServerChannel.Dropped == 0;

    await pair.ConnectAsync();

    Assert.Equal(1, pair.ClientChannel.Dropped);
    Assert.Equal(1, pair.ServerChannel.Dropped);
    Assert.True(CountFragments(pair.ClientChannel.Sent, DtlsHandshakeType.ClientHello, 0) >= 2);
    Assert.True(CountFragments(pair.ServerChannel.Sent, DtlsHandshakeType.HelloVerifyRequest, 0) >= 2);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenThePeerStaysSilent_FailsAtTheHandshakeTimeout()
  {
    await using var pair = TestPair.Create(handshakeTimeout: TimeSpan.FromMilliseconds(250));
    pair.ClientChannel.Drop = _ => true;
    pair.ServerChannel.Drop = _ => true;

    var exception = await Assert.ThrowsAsync<DtlsException>(() => pair.ConnectAsync());

    Assert.Contains("did not complete", exception.Message);
    Assert.Equal(RTCDtlsTransportState.Failed, pair.Client.State);
    Assert.Equal(RTCDtlsTransportState.Failed, pair.Server.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_WhenTheRemoteFingerprintIsAnotherCertificates_FailsTheHandshake()
  {
    using var stranger = RTCCertificate.GenerateCertificate();
    await using var pair = TestPair.Create(clientExpectation: stranger.Fingerprint);

    var exception = await Assert.ThrowsAsync<DtlsException>(() => pair.ConnectAsync());

    Assert.Contains("does not match the fingerprint", exception.Message);
    Assert.Equal(RTCDtlsTransportState.Failed, pair.Client.State);
    await WaitUntilAsync(() => pair.Server.State == RTCDtlsTransportState.Failed, _wait);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenTheFragmentLeavesNoRoomForTheRecordProtection_Throws()
  {
    using var certificate = RTCCertificate.GenerateCertificate();
    using var channel = new RecordingDatagramTransport();

    // Epoch 1 handshake records carry the AEAD overhead too, and one record is never split across
    // datagrams, so the fragment bound has to leave room for it inside the 1200-byte datagram.
    var ceiling = 1200
        - DtlsRecordCodec.HeaderLength
        - DtlsHandshakeCodec.HeaderLength
        - DtlsRecordCipher.ExplicitNonceLength
        - DtlsRecordCipher.TagLength;

    Assert.Throws<ArgumentOutOfRangeException>(() => new RTCDtlsTransport(
        DtlsRole.Server, certificate, null, channel, null, null, ceiling + 1));

    _ = new RTCDtlsTransport(DtlsRole.Server, certificate, null, channel, null, null, ceiling);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DatagramReceived_WhenARecordArrivesTwice_DeliversItOnce()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var received = new ConcurrentQueue<byte[]>();
    pair.Server.DatagramReceived += datagram => received.Enqueue(datagram.ToArray());

    pair.Client.Send([3, 1, 4, 1, 5]);
    await WaitUntilAsync(() => received.Count == 1, _wait);
    pair.ServerChannel.Inject(pair.ClientChannel.Sent.Last());
    await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);

    Assert.Single(received);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DisposeAsync_AfterTheHandshake_SendsCloseNotifyAndPutsThePeerIntoClosed()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();

    await pair.Client.DisposeAsync();

    Assert.Equal(RTCDtlsTransportState.Closed, pair.Client.State);
    await WaitUntilAsync(() => pair.Server.State == RTCDtlsTransportState.Closed, _wait);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task OnDatagram_WhenTheFatalAlertCannotBeSent_StillFailsTheTransport()
  {
    using var certificate = RTCCertificate.GenerateCertificate();
    using var channel = new RecordingDatagramTransport();
    await using var client = new RTCDtlsTransport(
        DtlsRole.Client, certificate, null, channel, TimeSpan.FromMilliseconds(40));

    var connecting = client.ConnectAsync(TestContext.Current.CancellationToken);

    // The channel dies after the first flight, so the alert that reports the next failure cannot go out.
    channel.SendFailure = new SocketException();
    var body = new byte[DtlsHandshakeCodec.HeaderLength];
    _ = DtlsHandshakeCodec.Encode(body, DtlsHandshakeType.CertificateRequest, 0, 0, [], 0);
    channel.Deliver(DtlsRecordCodec.Encode(DtlsContentType.Handshake, 0, 0, body));

    Assert.Equal(RTCDtlsTransportState.Failed, client.State);
    await Assert.ThrowsAsync<DtlsException>(() => connecting);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_AfterTheHandshake_CarriesEncryptedDatagramsBothWays()
  {
    await using var pair = TestPair.Create();
    await pair.ConnectAsync();
    var clientReceived = new ConcurrentQueue<byte[]>();
    var serverReceived = new ConcurrentQueue<byte[]>();
    var subscriberFaulted = false;
    pair.Client.DatagramReceived += datagram => clientReceived.Enqueue(datagram.ToArray());

    // A faulty subscriber is no reason to end the association.
    pair.Server.DatagramReceived += datagram =>
    {
      if (!subscriberFaulted)
      {
        subscriberFaulted = true;
        throw new InvalidOperationException("A faulty subscriber.");
      }

      serverReceived.Enqueue(datagram.ToArray());
    };

    pair.Client.Send([3, 1, 4]);
    pair.Client.Send([3, 1, 4, 1]);
    pair.Server.Send([1, 5, 9, 2]);

    await WaitUntilAsync(() => clientReceived.Count == 1 && serverReceived.Count == 1, _wait);
    Assert.Equal(new byte[] { 3, 1, 4, 1 }, serverReceived.Single());
    Assert.Equal(new byte[] { 1, 5, 9, 2 }, clientReceived.Single());

    // RFC 6347 section 4.1 keeps application data in records of the current epoch, which is epoch 1 here.
    var wire = FirstRecord(pair.ClientChannel.Sent.Last());
    Assert.Equal(DtlsContentType.ApplicationData, wire.Type);
    Assert.Equal(1, wire.Epoch);
    Assert.Equal(DtlsRecordCipher.ExplicitNonceLength + 4 + DtlsRecordCipher.TagLength, wire.Fragment.Length);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Send_BeforeTheHandshakeCompletes_Throws()
  {
    await using var pair = TestPair.Create();

    Assert.Throws<InvalidOperationException>(() => pair.Client.Send([1]));
  }





  private static IEnumerable<DtlsHandshakeFragment> AllFragments(byte[] datagram)
  {
    var remaining = datagram;
    while (DtlsRecordCodec.TryRead(remaining, out var record, out var consumed))
    {
      remaining = remaining[consumed..];
      if (record.Type != DtlsContentType.Handshake)
      {
        continue;
      }

      var payload = record.Fragment;
      while (!payload.IsEmpty && DtlsHandshakeCodec.TryRead(payload, record.SequenceNumber, out var fragment, out var fragmentConsumed))
      {
        yield return fragment;
        payload = payload[fragmentConsumed..];
      }
    }
  }

  private static bool ContainsRecord(byte[] datagram, DtlsContentType type)
  {
    var remaining = datagram;
    while (DtlsRecordCodec.TryRead(remaining, out var record, out var consumed))
    {
      if (record.Type == type)
      {
        return true;
      }

      remaining = remaining[consumed..];
    }

    return false;
  }

  private static int CountDatagramsWith(IEnumerable<byte[]> datagrams, DtlsContentType type)
  {
    return datagrams.Count(datagram => ContainsRecord(datagram, type));
  }

  private static int CountFragments(IEnumerable<byte[]> datagrams, DtlsHandshakeType type, ushort messageSequence)
  {
    return datagrams
        .SelectMany(AllFragments)
        .Count(fragment => fragment.Type == type && fragment.MessageSequence == messageSequence);
  }

  private static DtlsHandshakeFragment FirstFragment(DtlsRecord record)
  {
    Assert.True(DtlsHandshakeCodec.TryRead(record.Fragment, record.SequenceNumber, out var fragment, out _));
    return fragment;
  }

  private static DtlsRecord FirstHandshakeRecord(IEnumerable<byte[]> datagrams, DtlsHandshakeType type, ushort messageSequence)
  {
    foreach (var datagram in datagrams)
    {
      var remaining = datagram;
      while (DtlsRecordCodec.TryRead(remaining, out var record, out var consumed))
      {
        if (record.Type == DtlsContentType.Handshake
            && DtlsHandshakeCodec.TryRead(record.Fragment, record.SequenceNumber, out var fragment, out _)
            && fragment.Type == type
            && fragment.MessageSequence == messageSequence)
        {
          return record;
        }

        remaining = remaining[consumed..];
      }
    }

    throw new InvalidOperationException($"No datagram carried a {type} at message_seq {messageSequence}.");
  }

  private static DtlsRecord FirstRecord(byte[] datagram)
  {
    Assert.True(DtlsRecordCodec.TryRead(datagram, out var record, out _));
    return record;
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

  // A one-sided channel that records sends, can be told to fail them, and lets the test deliver a
  // datagram straight into the transport's receive path.
  private sealed class RecordingDatagramTransport : IDtlsDatagramTransport
  {
    private readonly ConcurrentQueue<byte[]> _sent = [];

    public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

    public Exception? SendFailure { get; set; }

    public void Deliver(ReadOnlyMemory<byte> datagram) => DatagramReceived?.Invoke(datagram);

    public void Dispose()
    {
    }

    public void Send(ReadOnlySpan<byte> datagram)
    {
      _sent.Enqueue(datagram.ToArray());
      if (SendFailure is { } failure)
      {
        throw failure;
      }
    }
  }

  private sealed class TestPair : IAsyncDisposable
  {
    private TestPair(
        RTCCertificate clientCertificate,
        RTCCertificate serverCertificate,
        PipeDatagramTransport clientChannel,
        PipeDatagramTransport serverChannel,
        RTCDtlsTransport client,
        RTCDtlsTransport server)
    {
      ClientCertificate = clientCertificate;
      ServerCertificate = serverCertificate;
      ClientChannel = clientChannel;
      ServerChannel = serverChannel;
      Client = client;
      Server = server;
    }

    public RTCDtlsTransport Client { get; }
    public RTCCertificate ClientCertificate { get; }
    public PipeDatagramTransport ClientChannel { get; }
    public RTCDtlsTransport Server { get; }
    public RTCCertificate ServerCertificate { get; }
    public PipeDatagramTransport ServerChannel { get; }

    public static TestPair Create(
        TimeSpan? handshakeTimeout = null,
        TimeSpan? retransmissionInterval = null,
        int? maxHandshakeFragmentLength = null,
        SdpFingerprint? clientExpectation = null,
        SdpFingerprint? serverExpectation = null,
        bool clientFingerprintOmitted = false)
    {
      var (left, right) = PipeDatagramTransport.CreatePair();
      var clientCertificate = RTCCertificate.GenerateCertificate();
      var serverCertificate = RTCCertificate.GenerateCertificate();
      var expected = clientFingerprintOmitted ? null : clientExpectation ?? serverCertificate.Fingerprint;
      var client = new RTCDtlsTransport(
          DtlsRole.Client,
          clientCertificate,
          expected,
          left,
          retransmissionInterval ?? _retransmissionInterval,
          handshakeTimeout,
          maxHandshakeFragmentLength ?? RTCDtlsTransport.DefaultMaxHandshakeFragmentLength);
      var server = new RTCDtlsTransport(
          DtlsRole.Server,
          serverCertificate,
          serverExpectation ?? clientCertificate.Fingerprint,
          right,
          retransmissionInterval ?? _retransmissionInterval,
          handshakeTimeout,
          maxHandshakeFragmentLength ?? RTCDtlsTransport.DefaultMaxHandshakeFragmentLength);
      return new TestPair(clientCertificate, serverCertificate, left, right, client, server);
    }

    public async Task ConnectAsync()
    {
      // The server must be listening before the client's first datagram can reach it. Calling it
      // first is enough, because ConnectAsync enters the Connecting state before its first await.
      var token = TestContext.Current.CancellationToken;
      var serverConnecting = Server.ConnectAsync(token);
      var clientConnecting = Client.ConnectAsync(token);
      await Task.WhenAll(clientConnecting, serverConnecting);
    }

    public async ValueTask DisposeAsync()
    {
      await Client.DisposeAsync();
      await Server.DisposeAsync();
      ClientChannel.Dispose();
      ServerChannel.Dispose();
      ClientCertificate.Dispose();
      ServerCertificate.Dispose();
    }
  }
}
