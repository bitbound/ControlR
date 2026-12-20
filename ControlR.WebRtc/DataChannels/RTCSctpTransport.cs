using System.Text;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.DataChannels;

// The SCTP association that carries data channels over one DTLS transport, with the DCEP
// negotiation of RFC 8832 on top of it.
public sealed class RTCSctpTransport : IAsyncDisposable
{
  // RFC 8832 section 3 reserves stream identifier 65535.
  private const int MaximumStreamIdentifier = 65534;

  private static readonly TimeSpan _shutdownTimeout = TimeSpan.FromSeconds(5);

  private readonly SctpAssociation _association;
  private readonly Dictionary<ushort, RTCDataChannel> _channels = [];
  private readonly object _gate = new();
  private readonly uint _localMaximumMessageSize;
  private readonly DtlsRole _role;

  private int _disposed;
  private int _nextStreamIdentifier;
  private RTCSctpTransportState _state = RTCSctpTransportState.Connecting;

  public RTCSctpTransport(
      DtlsRole role,
      RTCDtlsTransport datagramTransport,
      ushort localPort = 5000,
      ushort remotePort = 5000,
      uint remoteMaximumMessageSize = 65536)
      : this(role, new DtlsDatagramTransport(datagramTransport), localPort, remotePort, 1100, 1024 * 1024, null, remoteMaximumMessageSize)
  {
  }

  internal RTCSctpTransport(
      DtlsRole role,
      IDtlsDatagramTransport datagramTransport,
      ushort localPort,
      ushort remotePort,
      int maximumPacketLength,
      uint receiveBufferSize,
      TimeSpan? retransmissionTimeout,
      uint remoteMaximumMessageSize)
  {
    _role = role;
    _association = new SctpAssociation(datagramTransport, localPort, remotePort, maximumPacketLength, receiveBufferSize, retransmissionTimeout);
    _localMaximumMessageSize = receiveBufferSize;

    // RFC 8841 section 6 defaults the peer's maximum message size to 65536 when the attribute is
    // absent, and a value of zero means the peer accepts any size.
    MaximumMessageSize = remoteMaximumMessageSize == 0
        ? receiveBufferSize
        : Math.Min(remoteMaximumMessageSize, receiveBufferSize);

    // RFC 8832 section 6 gives the DTLS client the even stream identifiers and the server the odd.
    _nextStreamIdentifier = role == DtlsRole.Client ? 0 : 1;
    _association.MessageReceived += OnMessageReceived;
    _association.BytesDequeued += OnBytesDequeued;
    _association.Closed += OnAssociationEnded;
    _association.Failed += OnAssociationFailed;
  }

  // Fires for each data channel the peer opened.
  public event Action<RTCDataChannel>? DataChannelReceived;

  // The number of data channels that can exist at once, which the W3C RTCSctpTransport leaves
  // null until the association is connected.
  public ushort? MaxChannels { get; private set; }

  // The largest message send() accepts, which the W3C RTCSctpTransport derives from the peer's
  // advertised maximum and this endpoint's own buffer.
  public uint MaximumMessageSize { get; }
  public RTCSctpTransportState State
  {
    get
    {
      lock (_gate)
      {
        return _state;
      }
    }
  }

  // Runs the SCTP handshake. Both endpoints open actively, as RFC 8841 section 9.3 requires.
  public async Task ConnectAsync(CancellationToken cancellationToken = default)
  {
    await _association.ConnectAsync(cancellationToken).ConfigureAwait(false);
    lock (_gate)
    {
      // The association can fail right after it establishes, and this continuation runs
      // afterwards on a thread-pool thread, so a closed transport must not come back.
      if (_state == RTCSctpTransportState.Closed)
      {
        throw new InvalidOperationException("The SCTP transport was closed before it finished connecting.");
      }

      _state = RTCSctpTransportState.Connected;
      MaxChannels = (ushort)Math.Min(_association.InboundStreamCount, _association.OutboundStreamCount);
    }
  }

  // Opens an ordered and reliable data channel. The channel is returned while it is still
  // connecting, and it opens once the peer acknowledges it.
  public RTCDataChannel CreateDataChannel(string label, string? protocol = null)
  {
    ArgumentNullException.ThrowIfNull(label);
    return CreateDataChannel(new DataChannelOptions { Label = label, Protocol = protocol });
  }

  // Opens a data channel with the options of the W3C createDataChannel method. A channel that is
  // negotiated in band is open at once and sends no DATA_CHANNEL_OPEN.
  public RTCDataChannel CreateDataChannel(DataChannelOptions options)
  {
    ArgumentNullException.ThrowIfNull(options);
    var protocolName = options.Protocol ?? string.Empty;

    // The W3C createDataChannel throws a TypeError for a label or protocol longer than 65535 bytes.
    if (Encoding.UTF8.GetByteCount(options.Label) > ushort.MaxValue || Encoding.UTF8.GetByteCount(protocolName) > ushort.MaxValue)
    {
      throw new ArgumentException("A data channel label or protocol cannot be longer than 65535 bytes.", nameof(options));
    }

    // The DATA_CHANNEL_OPEN travels as one SCTP message, so it has to stay within the maximum the
    // peer advertised, or the peer can discard it and the channel would never open.
    var openLength = DcepOpenMessage.HeaderLength + Encoding.UTF8.GetByteCount(options.Label) + Encoding.UTF8.GetByteCount(protocolName);
    if (openLength > MaximumMessageSize)
    {
      throw new ArgumentException($"A data channel label and protocol cannot exceed {MaximumMessageSize} bytes together.", nameof(options));
    }

    // The W3C createDataChannel throws a TypeError when both reliability limits are set.
    if (options.MaxPacketLifeTime is not null && options.MaxRetransmits is not null)
    {
      throw new ArgumentException("A data channel cannot set both a maximum packet lifetime and a maximum retransmission count.", nameof(options));
    }

    if (options.Negotiated && options.Id is null)
    {
      throw new ArgumentException("A negotiated data channel needs an identifier.", nameof(options));
    }

    RTCDataChannel channel;
    lock (_gate)
    {
      if (_state != RTCSctpTransportState.Connected)
      {
        throw new InvalidOperationException("A data channel can be created only while the SCTP transport is connected.");
      }

      ushort identifier;
      if (options.Negotiated)
      {
        identifier = options.Id!.Value;

        // RFC 8831 section 6.5 limits a channel to the streams the association negotiated.
        if (identifier > MaximumStreamIdentifier
            || identifier >= _association.OutboundStreamCount
            || _channels.ContainsKey(identifier))
        {
          throw new InvalidOperationException("The identifier is already used or outside the range the peer allows.");
        }
      }
      else
      {
        identifier = AllocateStreamIdentifierLocked();
      }

      channel = new RTCDataChannel(
          _association,
          identifier,
          options,
          MaximumMessageSize,
          options.Negotiated ? RTCDataChannelState.Open : RTCDataChannelState.Connecting);
      _channels[channel.Id] = channel;
    }

    if (options.Negotiated)
    {
      return channel;
    }

    // RFC 8832 section 6 sends DATA_CHANNEL_OPEN on the stream the channel will use.
    var open = new byte[openLength];
    var length = DcepOpenMessage.Encode(
        open,
        ToChannelType(options),
        options.Priority,
        ToReliabilityParameter(options),
        options.Label,
        protocolName);

    try
    {
      _association.Send(channel.Id, WebRtcPayloadProtocolIdentifier.Dcep, open.AsMemory(0, length), true);
    }
    catch (Exception)
    {
      // A channel whose OPEN could not leave must not keep its stream identifier.
      lock (_gate)
      {
        _channels.Remove(channel.Id);
        _nextStreamIdentifier = Math.Min(_nextStreamIdentifier, channel.Id);
      }

      throw;
    }

    return channel;
  }

  // Shuts the association down gracefully, then releases the datagram channel.
  public async ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    try
    {
      if (_association.State == SctpAssociationState.Established)
      {
        using var timeout = new CancellationTokenSource(_shutdownTimeout);
        await _association.ShutdownAsync(timeout.Token).ConfigureAwait(false);
      }
    }
    catch (Exception)
    {
      // A shutdown that does not finish in time ends in an ABORT instead.
    }

    try
    {
      _association.Abort();
    }
    catch (Exception)
    {
      // The datagram channel can reject the ABORT packet, and the association still has to be released.
    }

    try
    {
      await _association.DisposeAsync().ConfigureAwait(false);
    }
    finally
    {
      CloseChannels();
    }
  }

  private static DcepChannelType ToChannelType(DataChannelOptions options)
  {
    if (options.MaxRetransmits is not null)
    {
      return options.Ordered ? DcepChannelType.PartialReliableRexmit : DcepChannelType.PartialReliableRexmitUnordered;
    }

    if (options.MaxPacketLifeTime is not null)
    {
      return options.Ordered ? DcepChannelType.PartialReliableTimed : DcepChannelType.PartialReliableTimedUnordered;
    }

    return options.Ordered ? DcepChannelType.Reliable : DcepChannelType.ReliableUnordered;
  }

  // RFC 8832 section 5.1 maps an inbound channel type and reliability parameter back onto the
  // options this endpoint sends with. A type outside the six of section 8.2.2 is reserved.
  private static DataChannelOptions? ToOptions(DcepOpenMessage open)
  {
    var options = new DataChannelOptions
    {
      Label = open.Label,
      Protocol = open.Protocol,
      Priority = open.Priority,
    };

    // The W3C algorithm clamps a reliability value above what the user agent supports.
    var reliability = (ushort)Math.Min(open.ReliabilityParameter, ushort.MaxValue);
    return open.ChannelType switch
    {
      DcepChannelType.Reliable => options,
      DcepChannelType.ReliableUnordered => options with { Ordered = false },
      DcepChannelType.PartialReliableRexmit => options with { MaxRetransmits = reliability },
      DcepChannelType.PartialReliableRexmitUnordered => options with { Ordered = false, MaxRetransmits = reliability },
      DcepChannelType.PartialReliableTimed => options with { MaxPacketLifeTime = reliability },
      DcepChannelType.PartialReliableTimedUnordered => options with { Ordered = false, MaxPacketLifeTime = reliability },
      _ => null,
    };
  }

  // RFC 8832 section 5.1 carries the retransmission count or the lifetime in milliseconds, and
  // ignores the field for a reliable channel.
  private static uint ToReliabilityParameter(DataChannelOptions options)
  {
    return options.MaxRetransmits ?? options.MaxPacketLifeTime ?? 0;
  }

  private ushort AllocateStreamIdentifierLocked()
  {
    // RFC 8831 section 6.5 limits a channel to the streams the association negotiated, so an
    // identifier beyond them could never carry a message.
    var limit = Math.Min(MaximumStreamIdentifier, _association.OutboundStreamCount - 1);
    while (_nextStreamIdentifier <= limit && _channels.ContainsKey((ushort)_nextStreamIdentifier))
    {
      _nextStreamIdentifier += 2;
    }

    if (_nextStreamIdentifier > limit)
    {
      throw new InvalidOperationException("No stream identifier is left for another data channel.");
    }

    var identifier = (ushort)_nextStreamIdentifier;
    _nextStreamIdentifier += 2;
    return identifier;
  }

  private void CloseChannels()
  {
    RTCDataChannel[] channels;
    lock (_gate)
    {
      _state = RTCSctpTransportState.Closed;
      channels = [.. _channels.Values];
      _channels.Clear();
    }

    foreach (var channel in channels)
    {
      channel.MarkClosed();
    }
  }

  private void HandleAckMessage(ushort streamId)
  {
    RTCDataChannel? channel;
    lock (_gate)
    {
      _channels.TryGetValue(streamId, out channel);
    }

    channel?.MarkOpen();
  }

  private void HandleDcepMessage(SctpReceivedMessage message)
  {
    var payload = message.Payload.Span;
    if (payload.IsEmpty)
    {
      return;
    }

    switch ((DcepMessageType)payload[0])
    {
      case DcepMessageType.DataChannelOpen:
        HandleOpenMessage(message.StreamId, payload);
        break;
      case DcepMessageType.DataChannelAck:
        HandleAckMessage(message.StreamId);
        break;
      default:
        // RFC 8832 section 8.2.1 reserves every other value, so an unknown type is ignored.
        break;
    }
  }

  private void HandleOpenMessage(ushort streamId, ReadOnlySpan<byte> payload)
  {
    // RFC 8832 section 6 closes a channel whose OPEN is malformed, lands on a used stream, or
    // breaks the parity rule. Closing needs the stream reset of RFC 6525, which this milestone
    // does not implement, so such a message is ignored.
    if (!DcepOpenMessage.TryParse(payload, out var open))
    {
      return;
    }

    var options = ToOptions(open);

    // The ACK is an outbound send, so an asymmetric peer that opens a stream above our outbound
    // range could not be answered on.
    if (options is null || streamId > MaximumStreamIdentifier
        || streamId >= _association.InboundStreamCount
        || streamId >= _association.OutboundStreamCount)
    {
      return;
    }

    RTCDataChannel channel;
    lock (_gate)
    {
      // The transport publishes Connected on a continuation that can lag the first OPEN, so the
      // association's own established state is the gate here.
      if (_state == RTCSctpTransportState.Closed || _association.State != SctpAssociationState.Established || _channels.ContainsKey(streamId))
      {
        return;
      }

      // The peer holds the other DTLS role, so its identifiers carry the opposite parity.
      var peerUsesEvenIdentifiers = _role == DtlsRole.Server;
      if ((streamId % 2 == 0) != peerUsesEvenIdentifiers)
      {
        return;
      }

      channel = new RTCDataChannel(
          _association,
          streamId,
          options,
          MaximumMessageSize,
          RTCDataChannelState.Open);
      _channels[streamId] = channel;
    }

    try
    {
      // RFC 8832 section 6 answers on the same stream with an ordered and reliable ACK.
      _association.Send(streamId, WebRtcPayloadProtocolIdentifier.Dcep, new byte[] { (byte)DcepMessageType.DataChannelAck }, true);
    }
    catch (Exception)
    {
      // A channel whose ACK could not leave must not stay registered as open.
      lock (_gate)
      {
        _channels.Remove(streamId);
      }

      return;
    }

    DataChannelReceived?.Invoke(channel);
  }

  private void OnAssociationEnded()
  {
    CloseChannels();
  }

  private void OnAssociationFailed(Exception reason)
  {
    CloseChannels();
  }

  private void OnBytesDequeued(ushort streamId, uint payloadProtocolIdentifier, long bytes)
  {
    // The W3C bufferedAmount counts the application data queued with send(). The DCEP control
    // messages and the one byte RFC 8831 section 6.6 sends in place of an empty message are not
    // application data, so they stay out of the count.
    if (payloadProtocolIdentifier is WebRtcPayloadProtocolIdentifier.Dcep
        or WebRtcPayloadProtocolIdentifier.StringEmpty
        or WebRtcPayloadProtocolIdentifier.BinaryEmpty)
    {
      return;
    }

    RTCDataChannel? channel;
    lock (_gate)
    {
      _channels.TryGetValue(streamId, out channel);
    }

    channel?.RemoveBufferedBytes(bytes);
  }

  private void OnMessageReceived(SctpReceivedMessage message)
  {
    if (message.PayloadProtocolIdentifier == WebRtcPayloadProtocolIdentifier.Dcep)
    {
      HandleDcepMessage(message);
      return;
    }

    RTCDataChannel? channel;
    lock (_gate)
    {
      _channels.TryGetValue(message.StreamId, out channel);
    }

    // RFC 8832 section 6 makes user data on an unused stream an error that closes the channel, and
    // RFC 8831 section 6.6 closes a channel on an unsupported identifier. Closing needs the stream
    // reset of RFC 6525, so both cases drop the message here.
    if (channel is null || message.Payload.Length > _localMaximumMessageSize)
    {
      return;
    }

    var isText = message.PayloadProtocolIdentifier is WebRtcPayloadProtocolIdentifier.String
        or WebRtcPayloadProtocolIdentifier.StringEmpty;
    var isBinary = message.PayloadProtocolIdentifier is WebRtcPayloadProtocolIdentifier.Binary
        or WebRtcPayloadProtocolIdentifier.BinaryEmpty;
    if (!isText && !isBinary)
    {
      return;
    }

    // RFC 8832 section 6 lets any received message finish the handshake of a channel this
    // endpoint opened.
    channel.MarkOpen();
    var isEmpty = message.PayloadProtocolIdentifier is WebRtcPayloadProtocolIdentifier.StringEmpty
        or WebRtcPayloadProtocolIdentifier.BinaryEmpty;
    channel.Deliver(new RTCDataChannelMessage(isEmpty ? ReadOnlyMemory<byte>.Empty : message.Payload, isText));
  }
}
