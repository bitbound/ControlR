using System.Buffers.Binary;
using System.Security.Cryptography;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Sctp;

// One SCTP association of RFC 9260 over a DTLS datagram channel. RFC 8261 section 6.1 makes the
// association single homed, and RFC 8841 section 9.3 has both endpoints open actively, so the
// association also resolves the initialization collision of RFC 9260 section 5.2.1.
internal sealed class SctpAssociation : IAsyncDisposable
{
  private const int AssociationMaxRetransmits = 10;
  private const uint DefaultReceiveBufferSize = 1024 * 1024;
  private const int MaxBurst = 4;
  private const int MaximumStreams = 65535;
  private const int MaxInitRetransmits = 8;
  private const int MinimumAdvertisedReceiveWindow = 1500;
  private const int MinimumChunkWireLength = 20;
  private const int MinimumPacketLength = 256;

  private static readonly TimeSpan _cookieLifespan = TimeSpan.FromSeconds(60);
  private static readonly TimeSpan _defaultRetransmissionTimeout = TimeSpan.FromSeconds(1);
  private static readonly TimeSpan _maximumRetransmissionTimeout = TimeSpan.FromSeconds(60);
  private static readonly TimeSpan _minimumRetransmissionTimeout = TimeSpan.FromSeconds(1);
  private static readonly TimeSpan _timerTick = TimeSpan.FromMilliseconds(25);

  private readonly CancellationTokenSource _closed = new();
  private readonly TaskCompletionSource _closedCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly byte[] _cookieSecret = RandomNumberGenerator.GetBytes(32);
  private readonly IDtlsDatagramTransport _datagrams;
  private readonly Dictionary<(ushort StreamId, uint PayloadProtocolIdentifier), long> _dequeuedBytes = [];
  private readonly TaskCompletionSource _established = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly object _gate = new();
  private readonly ushort _localPort;
  private readonly int _maximumPacketLength;
  private readonly int _maximumUserDataLength;
  private readonly Dictionary<ushort, ushort> _nextStreamSequenceNumbers = [];
  private readonly List<SctpOutboundChunk> _outbound = [];

  // The streams a FORWARD TSN named that the peer has not acknowledged yet. RFC 3758 section 3.6
  // makes the receiver examine only the streams a forward lists, and section 3.5 rule A2 lets the
  // sender drop an abandoned chunk from its queue once the point covers it, so a stream left out of
  // a later forward would wait for a report that never comes.
  private readonly Dictionary<ushort, ushort> _outstandingForwardStreams = [];
  private readonly Dictionary<ushort, int> _outstandingOrderedMessages = [];
  private readonly int _pathMaximumDataChunkSize;
  private readonly uint _receiveBufferSize;
  private readonly ushort _remotePort;
  private readonly byte[] _scratch;
  private readonly Dictionary<ushort, SctpReceiveStream> _streams = [];
  private readonly SctpTransmissionControl _transmission;

  private uint _advancedPeerAckPoint;
  private bool _awaitingAcknowledgementAfterTimeout;
  private int _disposed;

  // Whether a FORWARD TSN is out that the peer has not acknowledged. A stream list that grew since
  // the last acknowledgement needs reporting too, so this cannot be derived from the point alone.
  private bool _forwardTsnAwaitingAcknowledgement;
  private uint? _highestRetransmittedTsn;

  // The highest TSN this endpoint has put on the wire, which is all the peer can have received.
  private uint _highestSentTsn;
  private uint _inboundStreamCount;
  private int _initRetransmits;
  private uint _lastForwardTsnSent;
  private DateTimeOffset? _lastRetransmissionAt;
  private uint _localInitialTsn;
  private uint _localTag;
  private uint _nextTsn;
  private uint _outboundStreamCount;
  private uint _peerAdvertisedWindow;
  private uint _peerInitialTsn;
  private bool _peerSupportsForwardTsn;
  private uint? _peerTag;
  private bool _pendingClose;
  private byte[]? _pendingCookie;
  private Exception? _pendingFailure;
  private bool _receivedCookieEcho;
  private SctpReceiveWindow? _receiveWindow;
  private SctpOutboundChunk? _roundTripCandidate;
  private uint _sendCumulativeAckPoint;
  private int _shutdownRetransmits;
  private int _started;
  private SctpAssociationState _state = SctpAssociationState.New;
  private bool _stopProcessingPacket;
  private DateTimeOffset? _t1Expiry;
  private TimeSpan _t1Interval;
  private DateTimeOffset? _t2Expiry;
  private TimeSpan _t2Interval;
  private DateTimeOffset? _t3Expiry;
  private Task? _timerTask;
  private DateTimeOffset? _zeroWindowProbeAt;
  private SctpOutboundChunk? _zeroWindowProbeChunk;
  private TimeSpan _zeroWindowProbeInterval;

  public SctpAssociation(
      IDtlsDatagramTransport datagramTransport,
      ushort localPort,
      ushort remotePort,
      int maximumPacketLength = 1100,
      uint receiveBufferSize = DefaultReceiveBufferSize,
      TimeSpan? retransmissionTimeout = null)
  {
    ArgumentNullException.ThrowIfNull(datagramTransport);
    ArgumentOutOfRangeException.ThrowIfZero(localPort);
    ArgumentOutOfRangeException.ThrowIfZero(remotePort);
    ArgumentOutOfRangeException.ThrowIfLessThan(maximumPacketLength, MinimumPacketLength);
    ArgumentOutOfRangeException.ThrowIfLessThan(receiveBufferSize, (uint)MinimumAdvertisedReceiveWindow);

    _datagrams = datagramTransport;
    _localPort = localPort;
    _remotePort = remotePort;
    _maximumPacketLength = maximumPacketLength;
    _receiveBufferSize = receiveBufferSize;

    // RFC 8261 section 5 recommends a path MTU of at most 1200 bytes when the DF bit cannot be
    // set, so one DATA chunk plus the common header has to fit inside that budget.
    var available = maximumPacketLength - SctpPacketCodec.HeaderLength - SctpDataChunk.HeaderLength;
    _maximumUserDataLength = available - (available % 4);
    _scratch = new byte[maximumPacketLength];

    _pathMaximumDataChunkSize = SctpPacketCodec.PaddedLength(SctpDataChunk.HeaderLength + _maximumUserDataLength);
    var initialTimeout = retransmissionTimeout ?? _defaultRetransmissionTimeout;
    _transmission = new SctpTransmissionControl(
        _pathMaximumDataChunkSize,
        initialTimeout,
        _minimumRetransmissionTimeout,
        _maximumRetransmissionTimeout);
    _t1Interval = initialTimeout;
    _t2Interval = initialTimeout;
    _zeroWindowProbeInterval = initialTimeout;
    _datagrams.DatagramReceived += OnDatagramReceived;
  }

  // Fires with the application bytes that left the queue of a stream, which the association keeps
  // until the peer acknowledges them. The payload protocol identifier lets the layer above tell
  // its own control messages from the data it reports as buffered.
  internal event Action<ushort, uint, long>? BytesDequeued;

  // Fires once the association has ended by a graceful shutdown.
  internal event Action? Closed;

  // Fires when the association ended against this endpoint's will, with the reason.
  internal event Action<Exception>? Failed;

  // Fires for each reassembled user message, in the order the association delivers it.
  internal event Action<SctpReceivedMessage>? MessageReceived;

  internal int InboundStreamCount
  {
    get
    {
      lock (_gate)
      {
        return (int)_inboundStreamCount;
      }
    }
  }
  internal int OutboundStreamCount
  {
    get
    {
      lock (_gate)
      {
        return (int)_outboundStreamCount;
      }
    }
  }

  // The timeout the association retransmits with, which RFC 9260 section 6.3.1 derives from the
  // measured round trip time.
  internal TimeSpan RetransmissionTimeout
  {
    get
    {
      lock (_gate)
      {
        return _transmission.RetransmissionTimeout;
      }
    }
  }
  internal SctpAssociationState State
  {
    get
    {
      lock (_gate)
      {
        return _state;
      }
    }
  }

  // Sends an ABORT chunk and drops the association, which discards whatever is still queued.
  public void Abort()
  {
    List<byte[]> outbound;
    lock (_gate)
    {
      if (_state is SctpAssociationState.New or SctpAssociationState.Closed)
      {
        return;
      }

      outbound = [];
      var reason = "The SCTP association was closed."u8;
      var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + reason.Length)];
      var causeLength = SctpErrorCause.WriteUserInitiatedAbort(causes, reason);

      // RFC 9260 section 9.1 fills in the peer's tag and keeps DATA out of the packet.
      var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
      length += SctpAbortChunk.Encode(_scratch.AsSpan(length), false, causes.AsSpan(0, causeLength));
      outbound.Add(FinishPacket(length));
      CloseLocked();
    }

    Flush(outbound);
    RaisePendingNotifications();
  }

  // Runs the four way handshake of RFC 9260 section 5.1. Both endpoints may call this at once.
  public async Task ConnectAsync(CancellationToken cancellationToken = default)
  {
    if (Interlocked.Exchange(ref _started, 1) != 0)
    {
      throw new InvalidOperationException("The SCTP association was already started.");
    }

    List<byte[]> outbound;
    lock (_gate)
    {
      if (_state != SctpAssociationState.New)
      {
        throw new InvalidOperationException("The SCTP association was closed before it started.");
      }

      // RFC 9260 section 5.3.1 randomizes the tag and section 3.3.2 the initial TSN.
      _localTag = CreateTag();
      _localInitialTsn = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
      _nextTsn = _localInitialTsn;
      _sendCumulativeAckPoint = unchecked(_localInitialTsn - 1);
      _advancedPeerAckPoint = _sendCumulativeAckPoint;
      _lastForwardTsnSent = _sendCumulativeAckPoint;
      _highestSentTsn = _sendCumulativeAckPoint;
      _state = SctpAssociationState.CookieWait;
      outbound = [];
      SendInitLocked(outbound);
      _t1Expiry = DateTimeOffset.UtcNow + _t1Interval;
    }

    Flush(outbound);
    _timerTask = TimerLoopAsync(_closed.Token);
    await _established.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
  }

  // Releases the datagram channel and the timers without sending anything.
  public async ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    _datagrams.DatagramReceived -= OnDatagramReceived;
    await _closed.CancelAsync().ConfigureAwait(false);
    if (_timerTask is { } timer)
    {
      try
      {
        await timer.ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
      }
    }

    // The channel goes last, so a tick that was already running cannot flush into a disposed one.
    _datagrams.Dispose();

    lock (_gate)
    {
      _state = SctpAssociationState.Closed;
    }

    _established.TrySetException(new SctpException("The SCTP association was disposed before it completed."));
    _closedCompletion.TrySetResult();
    _closed.Dispose();
  }

  // Queues one user message, fragmented as RFC 9260 section 6.9 requires. A policy other than
  // the reliable one asks for the PR-SCTP service of RFC 3758 or RFC 7496.
  public void Send(
      ushort streamId,
      uint payloadProtocolIdentifier,
      ReadOnlyMemory<byte> payload,
      bool ordered,
      SctpReliabilityPolicy policy = default)
  {
    List<byte[]> outbound;
    lock (_gate)
    {
      // RFC 9260 section 9.2 has an endpoint refuse new data once a shutdown is under way.
      if (_state != SctpAssociationState.Established)
      {
        throw new InvalidOperationException("User data can be sent only while the association is established.");
      }

      if (streamId >= _outboundStreamCount)
      {
        throw new ArgumentOutOfRangeException(nameof(streamId), "The stream identifier is outside the range the peer allows.");
      }

      // RFC 9260 section 3.3.1 requires a DATA chunk to carry user data.
      if (payload.IsEmpty)
      {
        throw new ArgumentException("An SCTP user message cannot be empty.", nameof(payload));
      }

      outbound = [];
      var now = DateTimeOffset.UtcNow;

      // RFC 3758 section 3.3.2 forbids a FORWARD TSN to a peer that never advertised support, so
      // such a peer receives every message as a reliable one.
      EnqueueMessageLocked(streamId, payloadProtocolIdentifier, payload, ordered, _peerSupportsForwardTsn ? policy : SctpReliabilityPolicy.Reliable, now);
      TryTransmitLocked(now, outbound);
    }

    Flush(outbound);

    // A forward that went out inside this call can take abandoned bytes off the queue.
    RaiseDequeuedBytes();
  }

  // Runs the graceful shutdown of RFC 9260 section 9.2, which delivers whatever is still queued.
  public async Task ShutdownAsync(CancellationToken cancellationToken = default)
  {
    List<byte[]> outbound;
    lock (_gate)
    {
      if (_state is SctpAssociationState.New or SctpAssociationState.Closed)
      {
        return;
      }

      outbound = [];
      var now = DateTimeOffset.UtcNow;
      if (_state is SctpAssociationState.CookieWait or SctpAssociationState.CookieEchoed)
      {
        // An association that never reached ESTABLISHED has nothing to deliver, so it is aborted.
        var causes = new byte[SctpErrorCause.HeaderLength];
        var causeLength = SctpErrorCause.WriteUserInitiatedAbort(causes, []);
        var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
        length += SctpAbortChunk.Encode(_scratch.AsSpan(length), false, causes.AsSpan(0, causeLength));
        outbound.Add(FinishPacket(length));
        CloseLocked();
      }
      else
      {
        if (_state == SctpAssociationState.Established)
        {
          _state = SctpAssociationState.ShutdownPending;
        }

        TryFinishShutdownLocked(now, outbound);
      }
    }

    Flush(outbound);
    RaisePendingNotifications();
    await _closedCompletion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
  }

  private static byte[] BuildChunkBytes(SctpChunk chunk)
  {
    var bytes = new byte[SctpPacketCodec.ChunkHeaderLength + chunk.Value.Length];
    bytes[0] = (byte)chunk.Type;
    bytes[1] = chunk.Flags;
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)bytes.Length);
    chunk.Value.Span.CopyTo(bytes.AsSpan(SctpPacketCodec.ChunkHeaderLength));
    return bytes;
  }

  private static byte[] BuildInvalidMandatoryParameterCause()
  {
    var causes = new byte[SctpErrorCause.HeaderLength];
    SctpErrorCause.Write(causes, SctpErrorCauseCode.InvalidMandatoryParameter, []);
    return causes;
  }

  private static byte[] BuildInvalidStreamCause(ushort streamId)
  {
    var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + 4)];
    SctpErrorCause.WriteInvalidStreamIdentifier(causes, streamId);
    return causes;
  }

  private static byte[] BuildMissingStateCookieCause()
  {
    var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + 4 + 2)];
    SctpErrorCause.WriteMissingMandatoryParameter(causes, [(ushort)SctpParameterType.StateCookie]);
    return causes;
  }

  private static byte[] BuildUnresolvableAddressCause()
  {
    var causes = new byte[SctpErrorCause.HeaderLength];
    SctpErrorCause.Write(causes, SctpErrorCauseCode.UnresolvableAddress, []);
    return causes;
  }

  private static uint CreateTag()
  {
    // RFC 9260 section 5.3.1 allows any value except zero.
    uint tag;
    do
    {
      tag = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    }
    while (tag == 0);

    return tag;
  }

  // The stream list a FORWARD TSN chunk carries, which the chunk encoder takes as a list.
  private static List<(ushort StreamId, ushort StreamSequenceNumber)> ForwardEntries(
      IReadOnlyDictionary<ushort, ushort> streams)
  {
    var entries = new List<(ushort StreamId, ushort StreamSequenceNumber)>(streams.Count);
    foreach (var (streamId, streamSequenceNumber) in streams)
    {
      entries.Add((streamId, streamSequenceNumber));
    }

    return entries;
  }

  // RFC 9260 section 3.2.1 Table 3 decides an action only for a type the processing endpoint does
  // not recognize, so a type this stack knows takes none of them.
  private static bool IsRecognizedParameter(SctpParameterType type)
  {
    return Enum.IsDefined(type);
  }

  private static ReadOnlyMemory<byte>? ReadStateCookie(ReadOnlyMemory<byte> parameters)
  {
    var remaining = parameters;
    while (!remaining.IsEmpty && SctpParameterCodec.TryRead(remaining, out var parameter, out var consumed))
    {
      remaining = remaining[consumed..];
      if (parameter.Type == SctpParameterType.StateCookie)
      {
        return parameter.Value;
      }
    }

    return null;
  }

  private static bool SupportsForwardTsn(ReadOnlyMemory<byte> parameters)
  {
    var remaining = parameters;
    while (!remaining.IsEmpty && SctpParameterCodec.TryRead(remaining, out var parameter, out var consumed))
    {
      remaining = remaining[consumed..];
      if (parameter.Type == SctpParameterType.ForwardTsnSupported)
      {
        return true;
      }
    }

    return false;
  }

  // RFC 9260 section 3.2.1 Table 3 decides what an unrecognized parameter does. A parameter whose
  // type asks to be reported comes back in the INIT ACK inside an Unrecognized Parameter.
  private static bool TryScanParameters(ReadOnlyMemory<byte> parameters, out List<byte[]> unrecognized, out bool hasHostNameAddress)
  {
    unrecognized = [];
    hasHostNameAddress = false;
    var remaining = parameters;
    while (!remaining.IsEmpty)
    {
      if (!SctpParameterCodec.TryRead(remaining, out var parameter, out var consumed))
      {
        return false;
      }

      var declaredLength = BinaryPrimitives.ReadUInt16BigEndian(remaining.Span[2..]);
      var raw = remaining[..declaredLength];
      remaining = remaining[consumed..];

      if (parameter.Type == SctpParameterType.HostNameAddress)
      {
        hasHostNameAddress = true;
      }

      if (!IsRecognizedParameter(parameter.Type))
      {
        var action = (ushort)parameter.Type >> 14;
        if (action is 0b01 or 0b11)
        {
          var buffer = new byte[SctpPacketCodec.PaddedLength(SctpParameterCodec.HeaderLength + raw.Length)];
          SctpParameterCodec.Write(buffer, SctpParameterType.UnrecognizedParameter, raw.Span);
          unrecognized.Add(buffer);
        }

        if (action is 0b00 or 0b01)
        {
          break;
        }
      }
    }

    return true;
  }

  // RFC 3758 section 4.1 rule TR4 evaluates the lifetime of a message before it goes out again.
  private void AbandonExpiredMessagesLocked(DateTimeOffset now)
  {
    foreach (var chunk in _outbound)
    {
      if (!chunk.Message.Abandoned
          && chunk.Message.Policy.Lifetime is { } lifetime
          && now - chunk.Message.EnqueuedAt > lifetime)
      {
        AbandonMessageLocked(chunk.Message);
      }
    }
  }

  // RFC 3758 section 3.5 rules A2 and A3 treat every fragment of an abandoned message as finally
  // acknowledged and no longer outstanding.
  private void AbandonMessageLocked(SctpOutboundMessage message)
  {
    if (message.Abandoned)
    {
      return;
    }

    message.Abandoned = true;
    foreach (var chunk in _outbound)
    {
      if (ReferenceEquals(chunk.Message, message))
      {
        chunk.MarkedForRetransmission = false;
      }
    }

    // An abandoned chunk never becomes acknowledged, so a candidate pointing at one would stall
    // the round trip measurement for the life of the association.
    if (_roundTripCandidate is { } candidate && ReferenceEquals(candidate.Message, message))
    {
      _roundTripCandidate = null;
    }

    if (message.Outstanding)
    {
      message.Outstanding = false;
      DecrementOutstandingMessagesLocked(message.StreamId);
    }
  }

  // RFC 9260 section 12.4 makes an acknowledgement of a TSN this endpoint never sent a protocol
  // violation, so the association is aborted instead of dropping data the peer does not have.
  private bool AbortForUnsentAcknowledgementLocked(
      uint cumulativeTsnAck,
      IReadOnlyList<SctpGapAckBlock> gapAckBlocks,
      List<byte[]> outbound)
  {
    // The point of the last FORWARD TSN is the one TSN past the sent range the peer can report.
    var acknowledgesUnsent = SctpTsn.IsGreater(cumulativeTsnAck, _highestSentTsn)
        && SctpTsn.IsGreater(cumulativeTsnAck, _lastForwardTsnSent);
    foreach (var block in gapAckBlocks)
    {
      acknowledgesUnsent |= SctpTsn.IsGreater(SctpTsn.Add(cumulativeTsnAck, block.End), _highestSentTsn);
    }

    if (!acknowledgesUnsent)
    {
      return false;
    }

    var information = "Acknowledged a TSN that was never sent."u8;
    var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + information.Length)];
    var causeLength = SctpErrorCause.WriteProtocolViolation(causes, information);
    SendAbortLocked(outbound, _peerTag ?? 0, false, causes.AsSpan(0, causeLength));
    FailLocked(new SctpException("The peer acknowledged a TSN that was never sent."));
    return true;
  }

  private void AddDequeuedBytesLocked(SctpOutboundChunk chunk)
  {
    var key = (chunk.StreamId, chunk.PayloadProtocolIdentifier);
    _dequeuedBytes[key] = (_dequeuedBytes.TryGetValue(key, out var queued) ? queued : 0) + chunk.Payload.Length;
  }

  private void ApplyAcknowledgementLocked(
      uint cumulativeTsnAck,
      IReadOnlyList<SctpGapAckBlock> gapAckBlocks,
      DateTimeOffset now,
      List<byte[]> outbound,
      out bool cumulativeAdvanced)
  {
    cumulativeAdvanced = false;
    var flightsizeBefore = OutstandingBytesLocked();
    uint newlyAcknowledgedBytes = 0;
    uint? highestNewlyAcknowledged = null;

    // RFC 9260 section 6.7 removes every chunk the cumulative point covers.
    var index = 0;
    while (index < _outbound.Count && SctpTsn.IsLessOrEqual(_outbound[index].Tsn, cumulativeTsnAck))
    {
      var acknowledged = _outbound[index];

      // A chunk a gap block already covered was counted as newly acknowledged then, so its bytes
      // must not grow the window a second time. RFC 3758 section 3.5 rule A2 keeps an abandoned
      // chunk out of the window growth altogether.
      if (!acknowledged.Acknowledged && !acknowledged.Message.Abandoned)
      {
        newlyAcknowledgedBytes += (uint)acknowledged.WireLength;
      }

      // The chunk leaves the queue here, so it is marked acknowledged for the round trip
      // measurement and for anything else that reads the flag after the removal.
      acknowledged.Acknowledged = true;
      AddDequeuedBytesLocked(acknowledged);
      highestNewlyAcknowledged = acknowledged.Tsn;
      if (acknowledged.Ending && acknowledged.Message.Outstanding)
      {
        acknowledged.Message.Outstanding = false;
        DecrementOutstandingMessagesLocked(acknowledged.StreamId);
      }

      index++;
    }

    if (index > 0)
    {
      _outbound.RemoveRange(0, index);
      cumulativeAdvanced = true;
    }

    if (SctpTsn.IsGreaterOrEqual(cumulativeTsnAck, _sendCumulativeAckPoint))
    {
      _sendCumulativeAckPoint = cumulativeTsnAck;
    }

    // Only a FORWARD TSN moves the peer's cumulative point over a hole the sender will never fill,
    // so a point that reached the last forward proves the peer took the stream list with it.
    if (_forwardTsnAwaitingAcknowledgement
        && !SctpTsn.IsGreater(_lastForwardTsnSent, _sendCumulativeAckPoint))
    {
      _forwardTsnAwaitingAcknowledgement = false;
      _outstandingForwardStreams.Clear();
    }

    foreach (var block in gapAckBlocks)
    {
      var start = SctpTsn.Add(cumulativeTsnAck, block.Start);
      var end = SctpTsn.Add(cumulativeTsnAck, block.End);
      foreach (var candidate in _outbound)
      {
        if (candidate.Acknowledged
            || candidate.Message.Abandoned
            || SctpTsn.IsLess(candidate.Tsn, start)
            || SctpTsn.IsGreaterOrEqual(candidate.Tsn, SctpTsn.Add(end, 1)))
        {
          continue;
        }

        candidate.Acknowledged = true;
        newlyAcknowledgedBytes += (uint)candidate.WireLength;
        if (highestNewlyAcknowledged is null || SctpTsn.IsGreaterOrEqual(candidate.Tsn, highestNewlyAcknowledged.Value))
        {
          highestNewlyAcknowledged = candidate.Tsn;
        }
      }
    }

    // RFC 9260 section 6.2.1 rule D(iii) treats a TSN that left the gap blocks as a renege.
    var reneged = false;
    foreach (var candidate in _outbound)
    {
      if (!candidate.Acknowledged || candidate.Message.Abandoned || SctpTsn.IsLessOrEqual(candidate.Tsn, cumulativeTsnAck))
      {
        continue;
      }

      var covered = false;
      foreach (var block in gapAckBlocks)
      {
        var start = SctpTsn.Add(cumulativeTsnAck, block.Start);
        var end = SctpTsn.Add(cumulativeTsnAck, block.End);
        if (SctpTsn.IsGreaterOrEqual(candidate.Tsn, start) && SctpTsn.IsLessOrEqual(candidate.Tsn, end))
        {
          covered = true;
          break;
        }
      }

      if (covered)
      {
        continue;
      }

      candidate.Acknowledged = false;
      candidate.MissIndications++;
      reneged = true;
    }

    if (reneged)
    {
      // Rule R4 starts the retransmission timer when a previously acknowledged chunk goes missing.
      _t3Expiry ??= now + _transmission.RetransmissionTimeout;
    }

    // RFC 9260 section 7.2.4 counts a miss only for TSNs below the highest newly acknowledged one,
    // and for every missing TSN while fast recovery is under way and the cumulative point moved.
    if (highestNewlyAcknowledged is { } highest)
    {
      var everythingMissing = _transmission.InFastRecovery && cumulativeAdvanced;
      foreach (var candidate in _outbound)
      {
        if (candidate.Acknowledged || candidate.Message.Abandoned)
        {
          continue;
        }

        if (everythingMissing || SctpTsn.IsLess(candidate.Tsn, highest))
        {
          candidate.MissIndications++;
        }
      }
    }

    if (newlyAcknowledgedBytes > 0)
    {
      // RFC 9260 section 8.1 clears the error counter whenever data is acknowledged, and section
      // 7.2.3 lets new data flow again once an acknowledgement arrives.
      _transmission.ResetErrorCounter();
      _awaitingAcknowledgementAfterTimeout = false;
    }

    MeasureRoundTripTimeLocked(now);
    _transmission.OnAcknowledgement(newlyAcknowledgedBytes, flightsizeBefore, cumulativeTsnAck, _outbound.Count == 0);

    // RFC 9260 section 6.3.2 rules R2 and R3. A forward the peer has not caught up with keeps the
    // timer running, because RFC 3758 section 3.5 rule C5 wants one running while a FORWARD TSN
    // is out and rule A5 retries it when the timer expires.
    if (!_outbound.Exists(chunk => chunk.Sent && !chunk.Message.Abandoned)
        && !_forwardTsnAwaitingAcknowledgement)
    {
      _t3Expiry = null;
    }
    else if (cumulativeAdvanced)
    {
      _t3Expiry = now + _transmission.RetransmissionTimeout;
    }

    FastRetransmitLocked(now, outbound);
    TryTransmitLocked(now, outbound);
    TryFinishShutdownLocked(now, outbound);
  }

  // RFC 9260 section 6.1 starts a new episode of probing one RTO after the window closes again, so
  // the doubled interval returns to its starting value once the window opens or nothing is left.
  private void ClearZeroWindowProbeLocked()
  {
    _zeroWindowProbeAt = null;
    _zeroWindowProbeChunk = null;
    _zeroWindowProbeInterval = _transmission.RetransmissionTimeout;
  }

  private bool CloseLocked()
  {
    if (_state == SctpAssociationState.Closed)
    {
      return false;
    }

    _state = SctpAssociationState.Closed;
    _t1Expiry = null;
    _t2Expiry = null;
    _t3Expiry = null;
    _closedCompletion.TrySetResult();
    _pendingClose = true;
    return true;
  }

  private void DecrementOutstandingMessagesLocked(ushort streamId)
  {
    if (_outstandingOrderedMessages.TryGetValue(streamId, out var count))
    {
      _outstandingOrderedMessages[streamId] = Math.Max(0, count - 1);
    }
  }

  private void EnqueueMessageLocked(
      ushort streamId,
      uint payloadProtocolIdentifier,
      ReadOnlyMemory<byte> payload,
      bool ordered,
      SctpReliabilityPolicy policy,
      DateTimeOffset now)
  {
    var streamSequenceNumber = (ushort)0;
    if (ordered)
    {
      // RFC 9260 section 6.1 keeps at most 2^16 - 1 ordered user messages per stream in the send
      // window. A stream sequence number is assigned here, before the message goes out, so the cap
      // has to cover the queued messages as well. Counting only what was transmitted let two
      // messages with the same number be outstanding at once.
      var outstanding = _outstandingOrderedMessages.TryGetValue(streamId, out var count) ? count : 0;
      if (outstanding >= ushort.MaxValue)
      {
        throw new InvalidOperationException("A stream cannot have more than 65535 ordered messages waiting for acknowledgement.");
      }

      streamSequenceNumber = _nextStreamSequenceNumbers.TryGetValue(streamId, out var next) ? next : (ushort)0;
      _nextStreamSequenceNumbers[streamId] = unchecked((ushort)(streamSequenceNumber + 1));
      _outstandingOrderedMessages[streamId] = outstanding + 1;
    }

    // The association holds the bytes until the peer acknowledges them, so it owns a copy instead
    // of the caller's buffer.
    var owned = payload.ToArray();
    var message = new SctpOutboundMessage(policy, now, ordered, streamId, streamSequenceNumber);

    // RFC 9260 section 6.9 gives every fragment its own TSN and the message one stream sequence number.
    var offset = 0;
    while (offset < owned.Length)
    {
      var length = Math.Min(_maximumUserDataLength, owned.Length - offset);
      var beginning = offset == 0;
      var ending = offset + length == owned.Length;
      _outbound.Add(new SctpOutboundChunk(
          _nextTsn,
          streamId,
          streamSequenceNumber,
          payloadProtocolIdentifier,
          owned.AsMemory(offset, length),
          beginning,
          ending,
          !ordered,
          message));
      _nextTsn = SctpTsn.Add(_nextTsn, 1);
      offset += length;
    }
  }

  private void EstablishLocked()
  {
    _t1Expiry = null;
    _state = SctpAssociationState.Established;
    _receiveWindow ??= new SctpReceiveWindow(_peerInitialTsn, (int)(_receiveBufferSize / MinimumChunkWireLength));
    _established.TrySetResult();
  }

  private void Fail(Exception reason)
  {
    lock (_gate)
    {
      FailLocked(reason);
    }

    RaisePendingNotifications();
  }

  private bool FailLocked(Exception reason)
  {
    if (_state == SctpAssociationState.Closed)
    {
      return false;
    }

    _state = SctpAssociationState.Closed;
    _t1Expiry = null;
    _t2Expiry = null;
    _t3Expiry = null;
    _established.TrySetException(reason);
    _closedCompletion.TrySetResult();
    _pendingFailure = reason;
    return true;
  }

  private void FastRetransmitLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    // RFC 3758 section 4.1 rule TR4 evaluates the lifetime of a message before it goes out again.
    AbandonExpiredMessagesLocked(now);

    // RFC 9260 section 7.2.4 acts on the third miss indication for a TSN.
    var candidates = _outbound
        .Where(chunk => !chunk.Acknowledged && !chunk.Message.Abandoned && !chunk.FastRetransmitted && chunk.MissIndications >= 3)
        .ToList();
    if (candidates.Count == 0)
    {
      return;
    }

    var firstOutstanding = _outbound.Find(chunk => chunk.Sent && !chunk.Message.Abandoned);
    var highestOutstanding = _outbound.FindLast(chunk => chunk.Sent && !chunk.Message.Abandoned);
    var marked = new List<SctpOutboundChunk>();
    foreach (var chunk in candidates)
    {
      // RFC 7496 section 3.1 abandons a message whose retransmissions would exceed its limit, and
      // RFC 3758 section 3.5 rule F5 still applies the congestion adjustment below.
      if (chunk.Message.Policy.MaximumRetransmissions is { } limit && chunk.Retransmissions >= limit)
      {
        AbandonMessageLocked(chunk.Message);
        continue;
      }

      chunk.MarkedForRetransmission = true;
      chunk.FastRetransmitted = true;
      marked.Add(chunk);
    }

    if (highestOutstanding is not null)
    {
      _transmission.EnterFastRecovery(highestOutstanding.Tsn);
    }

    if (marked.Count == 0)
    {
      return;
    }

    // Step 3 sends one packet and ignores the congestion window for it.
    SendChunksLocked(marked, now, outbound, 1);

    // Step 4 restarts the timer only when the first outstanding chunk is being retransmitted.
    if (firstOutstanding is not null && marked.Contains(firstOutstanding))
    {
      _t3Expiry = now + _transmission.RetransmissionTimeout;
    }
  }

  private byte[] FinishPacket(int length)
  {
    var packet = _scratch.AsSpan(0, length).ToArray();
    SctpPacketCodec.WriteChecksum(packet);
    return packet;
  }

  private void Flush(List<byte[]>? packets)
  {
    if (packets is null)
    {
      return;
    }

    foreach (var packet in packets)
    {
      try
      {
        _datagrams.Send(packet);
      }
      catch (Exception exception)
      {
        // Any throw means the channel is unusable, and one that escapes would skip message
        // delivery in the receive path and surface a raw transport exception to the caller.
        Fail(new SctpException("The datagram channel under the SCTP association failed.", exception));
        return;
      }
    }
  }

  // Whether the peer already holds every stream entry the next FORWARD TSN would carry.
  private bool ForwardStreamsUnchangedLocked(IReadOnlyDictionary<ushort, ushort> streams)
  {
    if (streams.Count != _outstandingForwardStreams.Count)
    {
      return false;
    }

    foreach (var (streamId, streamSequenceNumber) in streams)
    {
      if (!_outstandingForwardStreams.TryGetValue(streamId, out var reported)
          || reported != streamSequenceNumber)
      {
        return false;
      }
    }

    return true;
  }

  private void HandleAbortLocked(SctpPacket packet, SctpChunk chunk)
  {
    if (!SctpAbortChunk.TryParse(chunk, out var abort))
    {
      return;
    }

    // RFC 9260 section 8.5.1 rule B accepts the peer's tag with the T bit clear, or the
    // reflected tag with the T bit set.
    var accepted = (!abort.ReflectsVerificationTag && packet.VerificationTag == _localTag)
        || (abort.ReflectsVerificationTag && _peerTag is { } peerTag && packet.VerificationTag == peerTag);
    if (!accepted)
    {
      return;
    }

    FailLocked(new SctpException("The peer aborted the SCTP association."));
  }

  private void HandleCookieAcknowledgementLocked()
  {
    // RFC 9260 section 5.2.5 discards a COOKIE ACK in any state but COOKIE ECHOED.
    if (_state != SctpAssociationState.CookieEchoed)
    {
      return;
    }

    EstablishLocked();
  }

  private void HandleCookieEchoLocked(SctpPacket packet, SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound)
  {
    if (!SctpStateCookie.TryVerify(_cookieSecret, chunk.Value.Span, now.ToUnixTimeMilliseconds(), out var contents, out var expired, out var stalenessMicroseconds))
    {
      // RFC 9260 section 5.1.5 step 2 discards a cookie that fails authentication silently.
      return;
    }

    // Step 3 compares the ports and the tag inside the cookie with the packet that carried it.
    if (contents.CreatorPort != packet.DestinationPort
        || contents.InitiatorPort != packet.SourcePort
        || contents.CreatorTag != packet.VerificationTag)
    {
      return;
    }

    if (_state == SctpAssociationState.ShutdownAckSent)
    {
      // RFC 9260 section 3.3.10.10 answers a cookie during a shutdown with the SHUTDOWN ACK again.
      SendShutdownAcknowledgementLocked(outbound);
      SendOperationErrorLocked(outbound, SctpErrorCauseCode.CookieReceivedWhileShuttingDown, []);
      return;
    }

    var localTagMatches = contents.CreatorTag == _localTag;
    var peerTagMatches = _peerTag is { } peerTag && contents.InitiatorTag == peerTag;

    // RFC 9260 section 5.2.4 keeps a cookie whose lifespan ran out valid while both tags match.
    if (expired && !(localTagMatches && peerTagMatches))
    {
      var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + 4)];
      var causeLength = SctpErrorCause.WriteStaleCookie(causes, stalenessMicroseconds);
      SendErrorChunkLocked(outbound, causes.AsSpan(0, causeLength));
      return;
    }

    if (localTagMatches && peerTagMatches)
    {
      // Table 12 case D: the peer echoed the cookie this association issued.
      _receivedCookieEcho = true;
      if (_state == SctpAssociationState.CookieEchoed)
      {
        EstablishLocked();
      }

      if (_state == SctpAssociationState.Established)
      {
        SendCookieAcknowledgementLocked(outbound);
      }

      return;
    }

    if (localTagMatches && _state is SctpAssociationState.CookieWait or SctpAssociationState.CookieEchoed)
    {
      // Table 12 case B: the peer answered this endpoint's INIT and then opened on its own, so it
      // may carry a tag this association has not seen. Its parameters come from the cookie.
      _peerTag = contents.InitiatorTag;
      _peerInitialTsn = contents.InitiatorInitialTsn;
      _peerAdvertisedWindow = contents.InitiatorReceiveWindow;
      _outboundStreamCount = (uint)Math.Min(MaximumStreams, (int)contents.InitiatorInboundStreams);
      _inboundStreamCount = (uint)Math.Min(MaximumStreams, (int)contents.InitiatorOutboundStreams);
      _receivedCookieEcho = true;
      EstablishLocked();
      SendCookieAcknowledgementLocked(outbound);
      return;
    }

    // Every other row of Table 12 needs the tie tags of an association restart, which this
    // milestone does not implement, and section 5.2.4 discards those cookies silently.
  }

  private void HandleDataLocked(SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound, List<SctpReceivedMessage> delivered)
  {
    // RFC 9260 section 6 takes DATA in the established states and in the ones where a shutdown
    // is in progress, and lets it ride along behind a COOKIE ECHO.
    var acceptable = _state is SctpAssociationState.Established
        or SctpAssociationState.ShutdownPending
        or SctpAssociationState.ShutdownSent
        or SctpAssociationState.ShutdownReceived
        || (_state == SctpAssociationState.CookieEchoed && _receivedCookieEcho);
    if (!acceptable || _receiveWindow is not { } window)
    {
      return;
    }

    if (!SctpDataChunk.TryParse(chunk, out var data))
    {
      return;
    }

    if (data.Payload.IsEmpty)
    {
      // RFC 9260 section 6.2 answers a DATA chunk with no user data with an ABORT.
      var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + 4)];
      var causeLength = SctpErrorCause.WriteNoUserData(causes, data.Tsn);
      SendAbortLocked(outbound, _peerTag ?? 0, false, causes.AsSpan(0, causeLength));
      FailLocked(new SctpException("The peer sent a DATA chunk with no user data."));
      return;
    }

    if (window.IsReceived(data.Tsn))
    {
      // RFC 9260 section 3.3.4 reports a repeated TSN in the next SACK.
      window.AddDuplicate(data.Tsn);
      return;
    }

    // RFC 9260 section 6.2 drops a chunk the receive buffer cannot hold and answers at once.
    if (!window.CanRecord(data.Tsn) || TotalBufferedBytesLocked() + data.Payload.Length > _receiveBufferSize)
    {
      return;
    }

    if (data.StreamId >= _inboundStreamCount)
    {
      // RFC 9260 section 6.5 acknowledges the chunk, reports the stream, and drops the data.
      SendErrorChunkLocked(outbound, BuildInvalidStreamCause(data.StreamId));
      window.Record(data.Tsn);
      return;
    }

    if (!_streams.TryGetValue(data.StreamId, out var stream))
    {
      stream = new SctpReceiveStream();
      _streams[data.StreamId] = stream;
    }

    if (!stream.TryAccept(data.StreamId, data, delivered))
    {
      // The fragment could not be placed, so it stays unacknowledged and the peer sends it again.
      return;
    }

    window.Record(data.Tsn);
  }

  private void HandleForwardTsnLocked(SctpChunk chunk, List<SctpReceivedMessage> delivered)
  {
    var acceptable = _state is SctpAssociationState.Established
        or SctpAssociationState.ShutdownPending
        or SctpAssociationState.ShutdownSent
        or SctpAssociationState.ShutdownReceived;
    if (!acceptable || _receiveWindow is not { } window || !SctpForwardTsnChunk.TryParse(chunk, out var newCumulativeTsn, out var streams))
    {
      return;
    }

    // RFC 3758 section 3.6 leaves a FORWARD TSN at or behind the cumulative point alone and still
    // answers it with a SACK, which the caller does by treating the chunk like DATA.
    if (SctpTsn.IsGreater(newCumulativeTsn, window.CumulativeTsnAck))
    {
      window.AdvanceTo(newCumulativeTsn);
      foreach (var stream in _streams.Values)
      {
        stream.DropAssembliesMissingAtOrBelow(window.CumulativeTsnAck);
      }
    }

    foreach (var (streamId, streamSequenceNumber) in streams)
    {
      // RFC 3758 section 3.6 has the receiver silently ignore identifiers outside the streams it
      // knows, which also stops a peer from growing the stream table with names it never opens.
      if (streamId >= _inboundStreamCount)
      {
        continue;
      }

      if (!_streams.TryGetValue(streamId, out var stream))
      {
        stream = new SctpReceiveStream();
        _streams[streamId] = stream;
      }

      stream.ReleaseThrough(streamId, streamSequenceNumber, delivered);
    }
  }

  private void HandleHeartbeatLocked(SctpChunk chunk, List<byte[]> outbound)
  {
    // RFC 9260 section 8.3 answers a HEARTBEAT with a HEARTBEAT ACK that copies the information.
    TryAddOversizedPacketLocked(outbound, SctpChunkType.HeartbeatAcknowledgement, chunk.Value.Span);
  }

  private void HandleInitAcknowledgementLocked(SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound)
  {
    // RFC 9260 section 5.2.3 discards an INIT ACK outside COOKIE WAIT.
    if (_state != SctpAssociationState.CookieWait || !SctpInitChunk.TryParse(chunk, out var init))
    {
      return;
    }

    if (init.InitiateTag == 0)
    {
      // RFC 9260 section 3.3.3 destroys the association and answers with an ABORT whose T bit is set.
      SendAbortLocked(outbound, 0, true, []);
      FailLocked(new SctpException("The peer answered the INIT with an initiate tag of zero."));
      return;
    }

    if (init.AdvertisedReceiverWindowCredit < MinimumAdvertisedReceiveWindow
        || init.OutboundStreams == 0
        || init.InboundStreams == 0)
    {
      SendAbortLocked(outbound, init.InitiateTag, false, BuildInvalidMandatoryParameterCause());
      FailLocked(new SctpException("The peer's INIT ACK carried an invalid mandatory parameter."));
      return;
    }

    var cookie = ReadStateCookie(init.Parameters);
    if (cookie is null)
    {
      SendAbortLocked(outbound, init.InitiateTag, false, BuildMissingStateCookieCause());
      FailLocked(new SctpException("The peer's INIT ACK carried no state cookie."));
      return;
    }

    // RFC 9260 section 5.1.1 takes the smaller of the two stream counts on each side.
    _peerTag = init.InitiateTag;
    _peerInitialTsn = init.InitialTsn;
    _peerAdvertisedWindow = init.AdvertisedReceiverWindowCredit;
    _outboundStreamCount = (uint)Math.Min(MaximumStreams, (int)init.InboundStreams);
    _inboundStreamCount = (uint)Math.Min(MaximumStreams, (int)init.OutboundStreams);

    // RFC 3758 section 3.3.2 records whether the peer can process a FORWARD TSN.
    _peerSupportsForwardTsn = SupportsForwardTsn(init.Parameters);

    // RFC 9260 section 5.1.4 answers with the cookie at once and waits for the COOKIE ACK.
    _pendingCookie = cookie.Value.ToArray();
    _state = SctpAssociationState.CookieEchoed;
    SendCookieEchoLocked(outbound, _pendingCookie);

    // RFC 9260 section 5.1.4 rule 3 counts COOKIE ECHO retransmissions on their own against
    // Max.Init.Retransmits, so the counter starts over instead of carrying the INIT phase total.
    _initRetransmits = 0;
    _t1Interval = _transmission.RetransmissionTimeout;
    _t1Expiry = now + _t1Interval;
  }

  private void HandleInitLocked(SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound)
  {
    if (_state == SctpAssociationState.ShutdownAckSent)
    {
      // RFC 9260 section 9.2 answers an INIT in this state with the SHUTDOWN ACK again.
      SendShutdownAcknowledgementLocked(outbound);
      return;
    }

    if (!SctpInitChunk.TryParse(chunk, out var init))
    {
      return;
    }

    if (init.InitiateTag == 0)
    {
      // RFC 9260 section 3.3.2 discards an INIT whose initiate tag is zero silently.
      return;
    }

    if (init.AdvertisedReceiverWindowCredit < MinimumAdvertisedReceiveWindow
        || init.OutboundStreams == 0
        || init.InboundStreams == 0)
    {
      SendAbortLocked(outbound, init.InitiateTag, false, BuildInvalidMandatoryParameterCause());
      return;
    }

    if (!TryScanParameters(init.Parameters, out var unrecognized, out var hasHostNameAddress))
    {
      return;
    }

    if (hasHostNameAddress)
    {
      // RFC 9260 section 3.3.2.1.4 forbids the Host Name Address parameter.
      SendAbortLocked(outbound, init.InitiateTag, false, BuildUnresolvableAddressCause());
      return;
    }

    // RFC 3758 section 3.3.2 records whether the peer can process a FORWARD TSN.
    _peerSupportsForwardTsn = SupportsForwardTsn(init.Parameters);

    // RFC 9260 sections 5.1.3, 5.2.1, and 5.2.2 answer every INIT with a cookie and no state.
    // A setup in progress keeps its tag, and an established association offers a fresh one so a
    // returning cookie cannot pass for this association's own.
    var responderTag = _state is SctpAssociationState.CookieWait or SctpAssociationState.CookieEchoed
        ? _localTag
        : CreateTag();
    SendInitAcknowledgementLocked(outbound, init, responderTag, unrecognized, now);
  }

  private void HandleOperationErrorLocked(SctpChunk chunk)
  {
    if (_state != SctpAssociationState.CookieEchoed)
    {
      // RFC 9260 section 5.2.6 discards the error outside COOKIE ECHOED.
      return;
    }

    var remaining = chunk.Value;
    while (!remaining.IsEmpty && SctpParameterCodec.TryRead(remaining, out var cause, out var consumed))
    {
      remaining = remaining[consumed..];
      if (cause.Type == (SctpParameterType)(ushort)SctpErrorCauseCode.StaleCookie)
      {
        // Section 5.2.6 alternative 2 gives up on an association whose cookie expired.
        FailLocked(new SctpException("The peer rejected the state cookie as stale."));
        return;
      }
    }
  }

  private void HandleSackLocked(SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound)
  {
    // RFC 9260 section 6 processes a SACK in the established states and may process one while
    // the cookie is echoed.
    if (_state is not (SctpAssociationState.Established
        or SctpAssociationState.ShutdownPending
        or SctpAssociationState.ShutdownReceived
        or SctpAssociationState.CookieEchoed))
    {
      return;
    }

    if (!SctpSackChunk.TryParse(chunk, out var sack))
    {
      return;
    }

    if (AbortForUnsentAcknowledgementLocked(sack.CumulativeTsnAck, sack.GapAckBlocks, outbound))
    {
      return;
    }

    // RFC 9260 section 6.2.1 rule D(i) drops a SACK whose cumulative point went backwards.
    if (SctpTsn.IsLess(sack.CumulativeTsnAck, _sendCumulativeAckPoint))
    {
      return;
    }

    _peerAdvertisedWindow = sack.AdvertisedReceiverWindowCredit;
    ApplyAcknowledgementLocked(sack.CumulativeTsnAck, sack.GapAckBlocks, now, outbound, out _);
  }

  private void HandleShutdownAcknowledgementLocked(SctpPacket packet, List<byte[]> outbound)
  {
    if (_state is SctpAssociationState.CookieWait or SctpAssociationState.CookieEchoed)
    {
      // RFC 9260 section 8.4 treats the chunk as out of the blue and reflects its tag.
      SendShutdownCompleteLocked(outbound, packet.VerificationTag, true);
      return;
    }

    if (_state is not (SctpAssociationState.ShutdownSent or SctpAssociationState.ShutdownAckSent))
    {
      return;
    }

    // RFC 9260 section 8.5.1 rule E exempts only the out-of-the-blue case, so this state compares
    // the tag before the chunk can end the association.
    if (packet.VerificationTag != _localTag)
    {
      return;
    }

    // RFC 9260 section 9.2 answers with SHUTDOWN COMPLETE and forgets the association.
    SendShutdownCompleteLocked(outbound, _peerTag ?? 0, false);
    CloseLocked();
  }

  private void HandleShutdownCompleteLocked(SctpPacket packet, SctpChunk chunk)
  {
    if (_state != SctpAssociationState.ShutdownAckSent)
    {
      // RFC 9260 section 8.5.1 rule C ignores the chunk outside SHUTDOWN ACK SENT.
      return;
    }

    var reflectsTag = (chunk.Flags & SctpAbortChunk.ReflectedTagFlag) != 0;
    var accepted = (!reflectsTag && packet.VerificationTag == _localTag)
        || (reflectsTag && _peerTag is { } peerTag && packet.VerificationTag == peerTag);
    if (!accepted)
    {
      return;
    }

    CloseLocked();
  }

  private void HandleShutdownLocked(SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound)
  {
    // RFC 9260 section 9.2 discards a SHUTDOWN while the association is still setting up.
    if (_state is SctpAssociationState.CookieWait or SctpAssociationState.CookieEchoed
        or SctpAssociationState.ShutdownAckSent or SctpAssociationState.Closed)
    {
      return;
    }

    if (!SctpShutdownChunk.TryParse(chunk, out var shutdown))
    {
      return;
    }

    if (AbortForUnsentAcknowledgementLocked(shutdown.CumulativeTsnAck, [], outbound))
    {
      return;
    }

    // Section 9.2 has the receiver check its outstanding data against the cumulative point.
    ApplyAcknowledgementLocked(shutdown.CumulativeTsnAck, [], now, outbound, out _);

    if (_state == SctpAssociationState.ShutdownSent)
    {
      // Section 9.2 answers a SHUTDOWN that crosses a SHUTDOWN with a SHUTDOWN ACK at once.
      SendShutdownAcknowledgementLocked(outbound);
      _state = SctpAssociationState.ShutdownAckSent;
      StartT2Locked(now);
      return;
    }

    if (_state is SctpAssociationState.Established or SctpAssociationState.ShutdownPending)
    {
      _state = SctpAssociationState.ShutdownReceived;
    }

    TryFinishShutdownLocked(now, outbound);
  }

  private void HandleUnknownChunkLocked(SctpChunk chunk, List<byte[]> outbound)
  {
    // RFC 9260 section 3.2 Table 2 decides what an unrecognized chunk type does to the packet.
    var action = (byte)chunk.Type >> 6;
    var report = action is 0b01 or 0b11;
    if (action is 0b00 or 0b01)
    {
      _stopProcessingPacket = true;
    }

    if (!report)
    {
      return;
    }

    var chunkBytes = BuildChunkBytes(chunk);
    var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + chunkBytes.Length)];
    var causeLength = SctpErrorCause.WriteUnrecognizedChunkType(causes, chunkBytes);
    TryAddOversizedPacketLocked(outbound, SctpChunkType.OperationError, causes.AsSpan(0, causeLength));
  }

  private void MeasureRoundTripTimeLocked(DateTimeOffset now)
  {
    if (_roundTripCandidate is not { } candidate || !candidate.Acknowledged || candidate.FirstSentAt is not { } sentAt)
    {
      return;
    }

    _roundTripCandidate = null;

    // RFC 9260 section 6.3.1 rule C5 skips a measurement when the chunk itself or one below it
    // was retransmitted after it first went out.
    if (candidate.Retransmitted)
    {
      return;
    }

    if (_lastRetransmissionAt is { } retransmissionAt
        && retransmissionAt >= sentAt
        && _highestRetransmittedTsn is { } highestRetransmitted
        && SctpTsn.IsLessOrEqual(candidate.Tsn, highestRetransmitted))
    {
      return;
    }

    _transmission.UpdateRoundTripTime(now - sentAt);
  }

  private void OnDatagramReceived(ReadOnlyMemory<byte> datagram)
  {
    List<byte[]>? outbound = null;
    List<SctpReceivedMessage>? delivered = null;
    lock (_gate)
    {
      // A datagram that arrives before ConnectAsync belongs to no association yet.
      if (_state is SctpAssociationState.New or SctpAssociationState.Closed)
      {
        return;
      }

      try
      {
        // RFC 9260 section 6.8 discards a packet whose checksum does not match.
        if (!SctpPacketCodec.TryRead(datagram, out var packet)
            || packet.DestinationPort != _localPort
            || packet.SourcePort != _remotePort)
        {
          return;
        }

        outbound = [];
        delivered = [];
        ProcessPacketLocked(packet, DateTimeOffset.UtcNow, outbound, delivered);
      }
      catch (Exception exception)
      {
        // An exception must not escape into the datagram channel's receive loop.
        FailLocked(new SctpException("The SCTP association failed while processing a packet.", exception));
      }
    }

    Flush(outbound);
    if (delivered is not null)
    {
      foreach (var message in delivered)
      {
        try
        {
          MessageReceived?.Invoke(message);
        }
        catch (Exception)
        {
          // A faulty subscriber is no reason to end the association.
        }
      }
    }

    RaisePendingNotifications();
  }

  // RFC 9260 defines outstanding data as the chunks whose TSNs were sent and are not acknowledged
  // yet, which leaves out a chunk a gap block covered and a chunk that was classified as lost and
  // not retransmitted yet. The congestion window and the peer's window are both measured against
  // this number.
  private uint OutstandingBytesLocked()
  {
    uint outstanding = 0;
    foreach (var chunk in _outbound)
    {
      if (chunk.Sent && !chunk.Acknowledged && !chunk.MarkedForRetransmission && !chunk.Message.Abandoned)
      {
        outstanding += (uint)chunk.WireLength;
      }
    }

    return outstanding;
  }

  private uint PeerReceiveWindowLocked()
  {
    var outstanding = OutstandingBytesLocked();
    return _peerAdvertisedWindow > outstanding ? _peerAdvertisedWindow - outstanding : 0;
  }

  private void ProcessChunkLocked(SctpPacket packet, SctpChunk chunk, DateTimeOffset now, List<byte[]> outbound, List<SctpReceivedMessage> delivered, ref bool sawData)
  {
    switch (chunk.Type)
    {
      case SctpChunkType.Data:
        sawData = true;
        HandleDataLocked(chunk, now, outbound, delivered);
        break;
      case SctpChunkType.ForwardTsn:
        // RFC 3758 section 3.6 answers a FORWARD TSN the way it answers DATA.
        sawData = true;
        HandleForwardTsnLocked(chunk, delivered);
        break;
      case SctpChunkType.Init:
        HandleInitLocked(chunk, now, outbound);
        break;
      case SctpChunkType.InitAcknowledgement:
        HandleInitAcknowledgementLocked(chunk, now, outbound);
        break;
      case SctpChunkType.CookieEcho:
        HandleCookieEchoLocked(packet, chunk, now, outbound);
        break;
      case SctpChunkType.CookieAcknowledgement:
        HandleCookieAcknowledgementLocked();
        break;
      case SctpChunkType.SelectiveAcknowledgement:
        HandleSackLocked(chunk, now, outbound);
        break;
      case SctpChunkType.Heartbeat:
        HandleHeartbeatLocked(chunk, outbound);
        break;
      case SctpChunkType.HeartbeatAcknowledgement:
        // RFC 9260 section 8.1 lets the receiver of a HEARTBEAT ACK keep the counter when data is
        // outstanding. This stack sends no HEARTBEAT, so an acknowledgement cannot prove alive a
        // path that has stopped acknowledging data, and a peer that answers only these would
        // retransmit forever without the association ever being closed.
        if (!_outbound.Exists(chunk => chunk.Sent && !chunk.Acknowledged && !chunk.Message.Abandoned))
        {
          _transmission.ResetErrorCounter();
        }

        break;
      case SctpChunkType.Abort:
        HandleAbortLocked(packet, chunk);
        break;
      case SctpChunkType.Shutdown:
        HandleShutdownLocked(chunk, now, outbound);
        break;
      case SctpChunkType.ShutdownAcknowledgement:
        HandleShutdownAcknowledgementLocked(packet, outbound);
        break;
      case SctpChunkType.ShutdownComplete:
        HandleShutdownCompleteLocked(packet, chunk);
        break;
      case SctpChunkType.OperationError:
        HandleOperationErrorLocked(chunk);
        break;
      default:
        HandleUnknownChunkLocked(chunk, outbound);
        break;
    }
  }

  private void ProcessPacketLocked(SctpPacket packet, DateTimeOffset now, List<byte[]> outbound, List<SctpReceivedMessage> delivered)
  {
    var chunks = new List<SctpChunk>();
    var remaining = packet.Chunks;
    while (!remaining.IsEmpty)
    {
      // RFC 9260 section 6.10 has the receiver drop a chunk the packet is too short to hold.
      if (!SctpPacketCodec.TryReadChunk(remaining, out var chunk, out var consumed))
      {
        break;
      }

      chunks.Add(chunk);
      remaining = remaining[consumed..];
    }

    if (chunks.Count == 0)
    {
      return;
    }

    _receivedCookieEcho = false;
    _stopProcessingPacket = false;
    if (chunks.Exists(chunk => chunk.Type == SctpChunkType.Init))
    {
      // RFC 9260 section 8.5.1 rule A takes an INIT only alone in a packet whose tag is zero.
      if (packet.VerificationTag != 0 || chunks.Count != 1)
      {
        return;
      }
    }
    else if (chunks[0].Type is not (SctpChunkType.CookieEcho or SctpChunkType.Abort
        or SctpChunkType.ShutdownComplete or SctpChunkType.ShutdownAcknowledgement)
        && packet.VerificationTag != _localTag)
    {
      // RFC 9260 section 8.5 discards a packet whose tag is not the one this endpoint chose.
      return;
    }

    var sawData = false;
    for (var index = 0; index < chunks.Count; index++)
    {
      if (_state == SctpAssociationState.Closed || _stopProcessingPacket)
      {
        break;
      }

      // RFC 9260 section 8.5.1 exempts each out-of-the-blue chunk type on its own, so a packet
      // whose tag does not match processes only its first chunk.
      if (index > 0 && packet.VerificationTag != _localTag)
      {
        break;
      }

      ProcessChunkLocked(packet, chunks[index], now, outbound, delivered, ref sawData);
    }

    if (_state == SctpAssociationState.Closed)
    {
      return;
    }

    // RFC 9260 section 6.2 answers every packet that carried DATA with exactly one SACK.
    if (sawData && _peerTag is not null)
    {
      SendSackLocked(outbound);
    }

    if (sawData && _state == SctpAssociationState.ShutdownSent)
    {
      // RFC 9260 section 9.2 answers every packet with DATA while a SHUTDOWN is out.
      SendShutdownLocked(outbound);
      StartT2Locked(now);
    }
  }

  private void ProcessRetransmissionTimerLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    if (_t3Expiry is not { } expiry || now < expiry)
    {
      return;
    }

    _t3Expiry = null;

    // RFC 9260 section 6.3.3 rules E1 and E2.
    _transmission.OnTimeout();
    if (_transmission.ErrorCounter > AssociationMaxRetransmits)
    {
      FailLocked(new SctpException("The peer stopped acknowledging data, so the association is closed."));
      return;
    }

    // Rule E3 sends the earliest outstanding chunks that fit one packet and leaves the rest
    // marked, because section 7.2.3 allows only one packet in flight after a timeout.
    // RFC 3758 section 4.1 rule TR4 evaluates the lifetime of a message before it goes out again.
    AbandonExpiredMessagesLocked(now);
    var outstanding = new List<SctpOutboundChunk>();
    foreach (var chunk in _outbound.FindAll(candidate => candidate.Sent && !candidate.Acknowledged && !candidate.Message.Abandoned))
    {
      // RFC 7496 section 3.1 abandons a message whose retransmissions would exceed its limit. The
      // congestion adjustment above still applies, as RFC 3758 section 3.5 rule F5 requires.
      if (chunk.Message.Policy.MaximumRetransmissions is { } limit && chunk.Retransmissions >= limit)
      {
        AbandonMessageLocked(chunk.Message);
        continue;
      }

      chunk.MarkedForRetransmission = true;
      outstanding.Add(chunk);
    }

    if (outstanding.Count > 0)
    {
      SendChunksLocked(outstanding, now, outbound, 1);
    }

    // RFC 3758 section 3.5 rule A5 retries a FORWARD TSN the peer has not caught up with.
    TryResendForwardTsnLocked(outbound);

    // RFC 9260 section 7.2.3 keeps the sender to that one packet until an acknowledgement arrives.
    _awaitingAcknowledgementAfterTimeout = true;
    _t3Expiry = now + _transmission.RetransmissionTimeout;
  }

  private void ProcessSetupTimerLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    if (_t1Expiry is not { } expiry || now < expiry)
    {
      return;
    }

    if (_initRetransmits >= MaxInitRetransmits)
    {
      FailLocked(new SctpException($"The peer did not answer the SCTP setup within {MaxInitRetransmits} retransmissions."));
      return;
    }

    // RFC 9260 section 5.1.4 retransmits the same INIT or COOKIE ECHO and doubles the timer.
    _initRetransmits++;
    _t1Interval = TimeSpan.FromTicks(Math.Min(_maximumRetransmissionTimeout.Ticks, _t1Interval.Ticks * 2));
    _t1Expiry = now + _t1Interval;
    if (_state == SctpAssociationState.CookieWait)
    {
      SendInitLocked(outbound);
    }
    else if (_pendingCookie is { } cookie)
    {
      SendCookieEchoLocked(outbound, cookie);
    }
  }

  private void ProcessShutdownTimerLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    if (_t2Expiry is not { } expiry || now < expiry)
    {
      return;
    }

    if (_shutdownRetransmits >= AssociationMaxRetransmits)
    {
      FailLocked(new SctpException("The peer did not answer the shutdown, so the association is closed."));
      return;
    }

    // RFC 9260 section 9.2 follows the timer rules of section 6.3 for T2.
    _shutdownRetransmits++;
    _t2Interval = TimeSpan.FromTicks(Math.Min(_maximumRetransmissionTimeout.Ticks, _t2Interval.Ticks * 2));
    _t2Expiry = now + _t2Interval;
    if (_state == SctpAssociationState.ShutdownSent)
    {
      SendShutdownLocked(outbound);
    }
    else
    {
      SendShutdownAcknowledgementLocked(outbound);
    }
  }

  private void ProcessTimersLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    switch (_state)
    {
      case SctpAssociationState.CookieWait:
      case SctpAssociationState.CookieEchoed:
        ProcessSetupTimerLocked(now, outbound);
        break;
      case SctpAssociationState.Established:
      case SctpAssociationState.ShutdownPending:
      case SctpAssociationState.ShutdownReceived:
        ProcessRetransmissionTimerLocked(now, outbound);
        if (_state == SctpAssociationState.Closed)
        {
          break;
        }

        TryTransmitLocked(now, outbound);
        TryZeroWindowProbeLocked(now, outbound);
        TryFinishShutdownLocked(now, outbound);
        break;
      case SctpAssociationState.ShutdownSent:
      case SctpAssociationState.ShutdownAckSent:
        ProcessShutdownTimerLocked(now, outbound);
        break;
    }
  }

  private void RaiseDequeuedBytes()
  {
    List<(ushort StreamId, uint PayloadProtocolIdentifier, long Bytes)> departures;
    lock (_gate)
    {
      if (_dequeuedBytes.Count == 0)
      {
        return;
      }

      departures = [.. _dequeuedBytes.Select(entry => (entry.Key.StreamId, entry.Key.PayloadProtocolIdentifier, entry.Value))];
      _dequeuedBytes.Clear();
    }

    foreach (var departure in departures)
    {
      try
      {
        BytesDequeued?.Invoke(departure.StreamId, departure.PayloadProtocolIdentifier, departure.Bytes);
      }
      catch (Exception)
      {
        // A faulty subscriber must not end the datagram channel's receive loop.
      }
    }
  }

  private void RaisePendingNotifications()
  {
    Exception? failure;
    bool closed;
    lock (_gate)
    {
      failure = _pendingFailure;
      closed = _pendingClose;
      _pendingFailure = null;
      _pendingClose = false;
    }

    try
    {
      if (failure is not null)
      {
        Failed?.Invoke(failure);
      }
      else if (closed)
      {
        Closed?.Invoke();
      }
    }
    catch (Exception)
    {
      // A faulty subscriber must not end the datagram channel's receive loop.
    }

    RaiseDequeuedBytes();
  }

  private void SendAbortLocked(List<byte[]> outbound, uint verificationTag, bool reflectsTag, ReadOnlySpan<byte> causes)
  {
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, verificationTag);
    length += SctpAbortChunk.Encode(_scratch.AsSpan(length), reflectsTag, causes);
    outbound.Add(FinishPacket(length));
  }

  private void SendChunksLocked(IReadOnlyList<SctpOutboundChunk> chunks, DateTimeOffset now, List<byte[]> outbound, int maximumPackets = int.MaxValue, bool isWindowProbe = false)
  {
    var index = 0;
    var packets = 0;
    while (index < chunks.Count && packets < maximumPackets)
    {
      var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
      var bundled = 0;
      while (index < chunks.Count)
      {
        var chunk = chunks[index];
        if (bundled > 0 && length + chunk.WireLength > _maximumPacketLength)
        {
          break;
        }

        length += SctpDataChunk.Encode(
            _scratch.AsSpan(length),
            chunk.Tsn,
            chunk.StreamId,
            chunk.StreamSequenceNumber,
            chunk.PayloadProtocolIdentifier,
            chunk.Payload.Span,
            chunk.Beginning,
            chunk.Ending,
            chunk.Unordered);
        index++;
        bundled++;
      }

      outbound.Add(FinishPacket(length));
      packets++;
    }

    for (var sent = 0; sent < index; sent++)
    {
      var chunk = chunks[sent];
      if (SctpTsn.IsGreater(chunk.Tsn, _highestSentTsn))
      {
        _highestSentTsn = chunk.Tsn;
      }

      if (!chunk.Sent)
      {
        chunk.Sent = true;
        chunk.FirstSentAt = now;
        if (!isWindowProbe)
        {
          _roundTripCandidate ??= chunk;
        }
      }
      else
      {
        chunk.Retransmitted = true;
        chunk.Retransmissions++;
        _lastRetransmissionAt = now;
        if (_highestRetransmittedTsn is not { } highest || SctpTsn.IsGreaterOrEqual(chunk.Tsn, highest))
        {
          _highestRetransmittedTsn = chunk.Tsn;
        }
      }

      chunk.LastSentAt = now;
      chunk.MarkedForRetransmission = false;
    }

    if (index > 0 && !isWindowProbe)
    {
      // RFC 9260 section 6.3.2 rule R1 starts the timer when data goes out and it is not running.
      _t3Expiry ??= now + _transmission.RetransmissionTimeout;
    }
  }

  private void SendCookieAcknowledgementLocked(List<byte[]> outbound)
  {
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpPacketCodec.WriteChunk(_scratch.AsSpan(length), SctpChunkType.CookieAcknowledgement, 0, []);
    outbound.Add(FinishPacket(length));
  }

  private void SendCookieEchoLocked(List<byte[]> outbound, ReadOnlySpan<byte> cookie)
  {
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpPacketCodec.WriteChunk(_scratch.AsSpan(length), SctpChunkType.CookieEcho, 0, cookie);
    outbound.Add(FinishPacket(length));
  }

  private void SendErrorChunkLocked(List<byte[]> outbound, ReadOnlySpan<byte> causes)
  {
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpPacketCodec.WriteChunk(_scratch.AsSpan(length), SctpChunkType.OperationError, 0, causes);
    outbound.Add(FinishPacket(length));
  }

  private void SendInitAcknowledgementLocked(List<byte[]> outbound, SctpInitChunk init, uint responderTag, List<byte[]> unrecognized, DateTimeOffset now)
  {
    // RFC 9260 section 3.3.3 keeps the outbound stream count within what the INIT allowed.
    var outboundStreams = (ushort)Math.Min(MaximumStreams, (int)init.InboundStreams);
    var contents = new SctpCookieContents(
        responderTag,
        _localInitialTsn,
        outboundStreams,
        MaximumStreams,
        _receiveBufferSize,
        _localPort,
        init.InitiateTag,
        init.InitialTsn,
        init.OutboundStreams,
        init.InboundStreams,
        init.AdvertisedReceiverWindowCredit,
        _remotePort,
        now.ToUnixTimeMilliseconds(),
        (uint)_cookieLifespan.TotalMilliseconds);
    var cookie = SctpStateCookie.Create(_cookieSecret, contents);

    // The cookie is mandatory, so a reported parameter that no longer fits is left out whole
    // rather than cut in half, which would leave the peer unable to parse the parameter list.
    var forwardTsnLength = SctpParameterCodec.HeaderLength;
    var available = _maximumPacketLength
        - SctpPacketCodec.HeaderLength
        - SctpPacketCodec.ChunkHeaderLength
        - SctpInitChunk.FixedValueLength
        - forwardTsnLength;
    var stateCookieLength = SctpPacketCodec.PaddedLength(SctpParameterCodec.HeaderLength + cookie.Length);
    var reported = new List<byte[]>();
    var reportedLength = 0;
    foreach (var parameter in unrecognized)
    {
      if (stateCookieLength + reportedLength + parameter.Length > available)
      {
        break;
      }

      reported.Add(parameter);
      reportedLength += parameter.Length;
    }

    var parameters = new byte[stateCookieLength + reportedLength + forwardTsnLength];
    SctpParameterCodec.Write(parameters, SctpParameterType.StateCookie, cookie);
    var offset = stateCookieLength;
    foreach (var parameter in reported)
    {
      parameter.CopyTo(parameters.AsSpan(offset));
      offset += parameter.Length;
    }

    // RFC 3758 section 3.3.2 lets an INIT ACK carry the parameter whether or not the INIT did.
    SctpParameterCodec.Write(parameters.AsSpan(offset), SctpParameterType.ForwardTsnSupported, []);

    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, init.InitiateTag);
    length += SctpInitChunk.Encode(
        _scratch.AsSpan(length),
        SctpChunkType.InitAcknowledgement,
        responderTag,
        _receiveBufferSize,
        outboundStreams,
        MaximumStreams,
        _localInitialTsn,
        parameters);
    outbound.Add(FinishPacket(length));
  }

  private void SendInitLocked(List<byte[]> outbound)
  {
    // RFC 3758 section 3.3.1 advertises the FORWARD TSN support this endpoint always offers.
    var parameters = new byte[SctpParameterCodec.HeaderLength];
    SctpParameterCodec.Write(parameters, SctpParameterType.ForwardTsnSupported, []);

    // RFC 8261 section 6.1 keeps address parameters out of an INIT that travels over DTLS.
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, 0);
    length += SctpInitChunk.Encode(
        _scratch.AsSpan(length),
        SctpChunkType.Init,
        _localTag,
        _receiveBufferSize,
        MaximumStreams,
        MaximumStreams,
        _localInitialTsn,
        parameters);
    outbound.Add(FinishPacket(length));
  }

  private void SendOperationErrorLocked(List<byte[]> outbound, SctpErrorCauseCode code, ReadOnlySpan<byte> information)
  {
    var causes = new byte[SctpPacketCodec.PaddedLength(SctpErrorCause.HeaderLength + information.Length)];
    var causeLength = SctpErrorCause.Write(causes, code, information);
    SendErrorChunkLocked(outbound, causes.AsSpan(0, causeLength));
  }

  private void SendSackLocked(List<byte[]> outbound)
  {
    if (_receiveWindow is not { } window)
    {
      return;
    }

    var buffered = TotalBufferedBytesLocked();
    var advertised = _receiveBufferSize > buffered ? _receiveBufferSize - (uint)buffered : 0;

    // RFC 9260 section 6.7 fits as many gap blocks as the packet allows.
    var available = _maximumPacketLength - SctpPacketCodec.HeaderLength - SctpPacketCodec.ChunkHeaderLength - SctpSackChunk.FixedValueLength;
    var maximumBlocks = Math.Max(0, (available - (window.DuplicateTsns.Count * 4)) / 4);
    var blocks = window.GetGapAckBlocks(maximumBlocks);

    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpSackChunk.Encode(_scratch.AsSpan(length), window.CumulativeTsnAck, advertised, blocks, window.DuplicateTsns);
    outbound.Add(FinishPacket(length));
    window.ClearDuplicates();
  }

  private void SendShutdownAcknowledgementLocked(List<byte[]> outbound)
  {
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpPacketCodec.WriteChunk(_scratch.AsSpan(length), SctpChunkType.ShutdownAcknowledgement, 0, []);
    outbound.Add(FinishPacket(length));
  }

  private void SendShutdownCompleteLocked(List<byte[]> outbound, uint verificationTag, bool reflectsTag)
  {
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, verificationTag);
    length += SctpPacketCodec.WriteChunk(
        _scratch.AsSpan(length),
        SctpChunkType.ShutdownComplete,
        reflectsTag ? SctpAbortChunk.ReflectedTagFlag : (byte)0,
        []);
    outbound.Add(FinishPacket(length));
  }

  private void SendShutdownLocked(List<byte[]> outbound)
  {
    // RFC 9260 section 9.2 carries the last sequential TSN this endpoint received.
    var cumulative = _receiveWindow?.CumulativeTsnAck ?? 0;
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpShutdownChunk.Encode(_scratch.AsSpan(length), cumulative);
    outbound.Add(FinishPacket(length));
  }

  private void StartT2Locked(DateTimeOffset now)
  {
    _shutdownRetransmits = 0;
    _t2Interval = _transmission.RetransmissionTimeout;
    _t2Expiry = now + _t2Interval;
  }

  private async Task TimerLoopAsync(CancellationToken cancellationToken)
  {
    try
    {
      while (!cancellationToken.IsCancellationRequested)
      {
        await Task.Delay(_timerTick, cancellationToken).ConfigureAwait(false);
        List<byte[]> outbound;
        lock (_gate)
        {
          if (_state == SctpAssociationState.Closed)
          {
            return;
          }

          outbound = [];
          ProcessTimersLocked(DateTimeOffset.UtcNow, outbound);
        }

        Flush(outbound);
        RaisePendingNotifications();
      }
    }
    catch (OperationCanceledException)
    {
    }
    catch (Exception exception)
    {
      Fail(new SctpException("The SCTP association failed while its timers ran.", exception));
    }
  }

  private int TotalBufferedBytesLocked()
  {
    var buffered = 0;
    foreach (var stream in _streams.Values)
    {
      buffered += stream.BufferedBytes;
    }

    return buffered;
  }

  // Builds a packet whose length the peer decides, which is the shape of a heartbeat echo and of a
  // report that quotes an unknown chunk. The scratch buffer holds the packets this endpoint
  // sends, so such a response gets a buffer of its own. One that would exceed what the datagram
  // channel carries is dropped, because a peer must not be able to end the association by sending
  // a chunk that is merely large.
  private void TryAddOversizedPacketLocked(List<byte[]> outbound, SctpChunkType type, ReadOnlySpan<byte> value)
  {
    var packetLength = SctpPacketCodec.HeaderLength
        + SctpPacketCodec.PaddedLength(SctpPacketCodec.ChunkHeaderLength + value.Length);
    if (packetLength > DtlsRecordCodec.MaxPlaintextLength)
    {
      return;
    }

    var packet = new byte[packetLength];
    var length = SctpPacketCodec.WriteHeader(packet, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpPacketCodec.WriteChunk(packet.AsSpan(length), type, 0, value);
    SctpPacketCodec.WriteChecksum(packet.AsSpan(0, length));
    outbound.Add(packet);
  }

  // RFC 3758 section 3.5 rules C2 to C5 move the advanced peer acknowledgement point over the
  // abandoned chunks and tell the peer about it with a FORWARD TSN.
  private void TryAdvanceForwardTsnLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    if (!_peerSupportsForwardTsn || _state == SctpAssociationState.Closed)
    {
      return;
    }

    // Rule C1 keeps the point at least at the cumulative point the peer last reported.
    var point = SctpTsn.IsGreater(_sendCumulativeAckPoint, _advancedPeerAckPoint)
        ? _sendCumulativeAckPoint
        : _advancedPeerAckPoint;
    var abandonedStreams = new Dictionary<ushort, ushort>(_outstandingForwardStreams);
    var covered = false;
    var available = _maximumPacketLength
        - SctpPacketCodec.HeaderLength
        - SctpPacketCodec.ChunkHeaderLength
        - SctpForwardTsnChunk.FixedValueLength;
    foreach (var chunk in _outbound)
    {
      if (!chunk.Acknowledged && !chunk.Message.Abandoned)
      {
        break;
      }

      // Rule C4 lowers the point to the last TSN whose report still fits one packet.
      if (chunk.Message.Abandoned
          && !chunk.Unordered
          && !abandonedStreams.ContainsKey(chunk.StreamId)
          && ((abandonedStreams.Count + 1) * SctpForwardTsnChunk.StreamEntryLength) > available)
      {
        break;
      }

      point = chunk.Tsn;
      if (!chunk.Message.Abandoned)
      {
        continue;
      }

      covered = true;

      // Rule C4 reports the highest abandoned stream sequence number of each stream, and never
      // reports a stream for a chunk that carries no stream sequence number.
      if (!chunk.Unordered
          && (!abandonedStreams.TryGetValue(chunk.StreamId, out var reported)
              || SctpStreamSequence.IsGreater(chunk.StreamSequenceNumber, reported)))
      {
        abandonedStreams[chunk.StreamId] = chunk.StreamSequenceNumber;
      }
    }

    if (SctpTsn.IsGreater(point, _advancedPeerAckPoint))
    {
      _advancedPeerAckPoint = point;
    }

    if (!covered)
    {
      return;
    }

    // An abandoned chunk the point covers is finally acknowledged, so it leaves the queue.
    foreach (var chunk in _outbound.FindAll(candidate => candidate.Message.Abandoned && SctpTsn.IsLessOrEqual(candidate.Tsn, _advancedPeerAckPoint)))
    {
      AddDequeuedBytesLocked(chunk);
    }

    _outbound.RemoveAll(chunk => chunk.Message.Abandoned && SctpTsn.IsLessOrEqual(chunk.Tsn, _advancedPeerAckPoint));

    if (!SctpTsn.IsGreater(_advancedPeerAckPoint, _lastForwardTsnSent) && ForwardStreamsUnchangedLocked(abandonedStreams))
    {
      return;
    }

    var entries = ForwardEntries(abandonedStreams);
    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, _peerTag ?? 0);
    length += SctpForwardTsnChunk.Encode(_scratch.AsSpan(length), _advancedPeerAckPoint, entries);
    outbound.Add(FinishPacket(length));
    _lastForwardTsnSent = _advancedPeerAckPoint;
    _forwardTsnAwaitingAcknowledgement = true;
    _outstandingForwardStreams.Clear();
    foreach (var (streamId, streamSequenceNumber) in entries)
    {
      _outstandingForwardStreams[streamId] = streamSequenceNumber;
    }

    // Rule C5 keeps a retransmission timer running while a FORWARD TSN is out.
    _t3Expiry ??= now + _transmission.RetransmissionTimeout;
  }

  private void TryFinishShutdownLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    if (_state is not (SctpAssociationState.ShutdownPending or SctpAssociationState.ShutdownReceived)
        || _outbound.Count > 0)
    {
      return;
    }

    if (_state == SctpAssociationState.ShutdownPending)
    {
      SendShutdownLocked(outbound);
      _state = SctpAssociationState.ShutdownSent;
    }
    else
    {
      SendShutdownAcknowledgementLocked(outbound);
      _state = SctpAssociationState.ShutdownAckSent;
    }

    StartT2Locked(now);
  }

  // RFC 3758 section 3.5 rule A5 retries the forward when the retransmission timer expires, and
  // rule C5 keeps that timer running. A lost FORWARD TSN would otherwise leave the receiver
  // waiting for chunks the sender will never send again.
  private void TryResendForwardTsnLocked(List<byte[]> outbound)
  {
    if (!_peerSupportsForwardTsn
        || _state == SctpAssociationState.Closed
        || _peerTag is not { } peerTag
        || !_forwardTsnAwaitingAcknowledgement)
    {
      return;
    }

    var length = SctpPacketCodec.WriteHeader(_scratch, _localPort, _remotePort, peerTag);
    length += SctpForwardTsnChunk.Encode(_scratch.AsSpan(length), _lastForwardTsnSent, ForwardEntries(_outstandingForwardStreams));
    outbound.Add(FinishPacket(length));
  }

  private void TryTransmitLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    if (_state is not (SctpAssociationState.Established
        or SctpAssociationState.ShutdownPending
        or SctpAssociationState.ShutdownReceived))
    {
      return;
    }

    var toSend = new List<SctpOutboundChunk>();

    // RFC 3758 section 4.1 rule TR4 evaluates the lifetime of a queued message before it goes out.
    AbandonExpiredMessagesLocked(now);

    // RFC 9260 section 6.1 rule C sends what is marked for retransmission before new data, and
    // keeps the burst inside the congestion window. RFC 9260 section 6.2.1 rule B takes a
    // retransmitted chunk out of the peer's window again.
    var retransmissionBudget = _transmission.CongestionWindow;
    var window = PeerReceiveWindowLocked();
    var retransmissionBytes = 0u;
    foreach (var chunk in _outbound)
    {
      if (!chunk.MarkedForRetransmission || chunk.Acknowledged || chunk.Message.Abandoned)
      {
        continue;
      }

      if ((uint)chunk.WireLength > retransmissionBudget)
      {
        break;
      }

      retransmissionBudget -= (uint)chunk.WireLength;
      retransmissionBytes += (uint)chunk.WireLength;
      window = window > (uint)chunk.WireLength ? window - (uint)chunk.WireLength : 0;
      toSend.Add(chunk);
    }

    // RFC 9260 section 6.1 rule D limits a burst of new data to Max.Burst packets, and section
    // 7.2.3 keeps new data out until an acknowledgement follows a timeout. A chunk marked for
    // retransmission left the outstanding count when loss recovery marked it, so the copy heading
    // out now has to be charged back or the new-data allowance would double the congestion window.
    var flightsize = OutstandingBytesLocked() + retransmissionBytes;
    var burstLimit = flightsize + (uint)(MaxBurst * _pathMaximumDataChunkSize);
    var allowed = Math.Min(_transmission.CongestionWindow, burstLimit);
    if (!_awaitingAcknowledgementAfterTimeout)
    {
      foreach (var chunk in _outbound)
      {
        if (chunk.Sent || chunk.Message.Abandoned)
        {
          continue;
        }

        // Rule B stops new data once the congestion window is full.
        if (flightsize >= allowed)
        {
          break;
        }

        // Rule A stops new data the peer's window cannot hold.
        if (window < (uint)chunk.WireLength)
        {
          break;
        }

        toSend.Add(chunk);
        flightsize += (uint)chunk.WireLength;
        window -= (uint)chunk.WireLength;
      }
    }

    if (toSend.Count > 0)
    {
      // RFC 9260 section 6.10 keeps the DATA chunks of a packet in increasing TSN order.
      toSend.Sort(static (first, second) => SctpTsn.Compare(first.Tsn, second.Tsn));
      SendChunksLocked(toSend, now, outbound);
    }

    TryAdvanceForwardTsnLocked(now, outbound);
  }

  private void TryZeroWindowProbeLocked(DateTimeOffset now, List<byte[]> outbound)
  {
    // RFC 9260 section 9.2 keeps a draining endpoint transmitting until the queue is empty, so the
    // states that still send above are the states that must still probe.
    if (_state is not (SctpAssociationState.Established
        or SctpAssociationState.ShutdownPending
        or SctpAssociationState.ShutdownReceived))
    {
      return;
    }

    // A probe that went out and was never acknowledged goes again on the doubled interval, because
    // a lost probe would stall the association for good. Rule A keeps it out of the retransmission
    // timer, so nothing else would send it again.
    var outstandingProbe = _zeroWindowProbeChunk is { } candidate
        && !candidate.Acknowledged
        && !candidate.Message.Abandoned
        && _outbound.Contains(candidate)
        ? candidate
        : null;
    var next = _outbound.Find(chunk => !chunk.Sent && !chunk.Message.Abandoned);

    if (next is null && outstandingProbe is null)
    {
      ClearZeroWindowProbeLocked();
      return;
    }

    // RFC 9260 section 6.1 rule A probes only while the peer's window cannot hold the next chunk.
    if (next is not null && PeerReceiveWindowLocked() >= (uint)next.WireLength)
    {
      ClearZeroWindowProbeLocked();
      return;
    }

    SctpOutboundChunk probe;
    if (outstandingProbe is not null)
    {
      probe = outstandingProbe;
    }
    else if (_outbound.Exists(chunk => chunk.Sent && !chunk.Message.Abandoned))
    {
      // Anything else in flight waits for its own acknowledgement.
      ClearZeroWindowProbeLocked();
      return;
    }
    else
    {
      probe = next!;
    }

    // RFC 7496 section 3.1 counts a probe that goes out again as a retransmission, so a message
    // that reached its limit is abandoned instead of probed.
    if (probe.Sent
        && probe.Message.Policy.MaximumRetransmissions is { } retransmissionLimit
        && probe.Retransmissions >= retransmissionLimit)
    {
      AbandonMessageLocked(probe.Message);
      ClearZeroWindowProbeLocked();
      TryAdvanceForwardTsnLocked(now, outbound);
      return;
    }

    _zeroWindowProbeAt ??= now + _zeroWindowProbeInterval;
    if (now < _zeroWindowProbeAt.Value)
    {
      return;
    }

    // Rule A keeps a probe out of the retransmission timer and the round trip measurement, because
    // the receiver may hold its window closed for an indefinite time. One packet always fits the
    // congestion window, whose floor is the path maximum data chunk size.
    SendChunksLocked([probe], now, outbound, isWindowProbe: true);
    _zeroWindowProbeChunk = probe;
    _zeroWindowProbeInterval = TimeSpan.FromTicks(Math.Min(_maximumRetransmissionTimeout.Ticks, _zeroWindowProbeInterval.Ticks * 2));
    _zeroWindowProbeAt = now + _zeroWindowProbeInterval;
  }
}
