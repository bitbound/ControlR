using System.Text;
using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.DataChannels;

// One data channel of the W3C RTCDataChannel, which RFC 8831 section 6.4 realizes as a pair of
// SCTP streams that share one stream identifier.
public sealed class RTCDataChannel
{
  // The most application bytes one channel may have queued, the same send-queue limit both browser
  // engines hold bufferedAmount under.
  public const long MaxSendQueueSize = 16L * 1024 * 1024;

  private readonly SctpAssociation _association;
  private readonly object _gate = new();
  private readonly uint _maximumMessageSize;
  private readonly SctpReliabilityPolicy _policy;

  private long _bufferedAmount;
  private long _bufferedAmountLowThreshold;
  private RTCDataChannelState _readyState;

  internal RTCDataChannel(
      SctpAssociation association,
      ushort id,
      DataChannelOptions options,
      uint maximumMessageSize,
      RTCDataChannelState readyState)
  {
    _association = association;
    _maximumMessageSize = maximumMessageSize;
    _policy = ToPolicy(options);
    Id = id;
    Label = options.Label;
    Protocol = options.Protocol ?? string.Empty;
    Ordered = options.Ordered;
    MaxPacketLifeTime = options.MaxPacketLifeTime;
    MaxRetransmits = options.MaxRetransmits;
    Negotiated = options.Negotiated;
    _readyState = readyState;
  }

  // Fires when the channel has closed, which happens when the SCTP association ends.
  public event Action? Closed;

  // Fires when BufferedAmount decreases from above BufferedAmountLowThreshold to at or below it.
  public event Action? BufferedAmountLow;

  // Fires for each message the peer sent on this channel.
  public event Action<RTCDataChannelMessage>? MessageReceived;

  // Fires when the peer acknowledged DATA_CHANNEL_OPEN. A channel the peer opened is delivered
  // already open, so this event fires only for a channel this endpoint created.
  public event Action? Opened;

  // The application bytes queued with send() that the association still holds. The W3C attribute
  // counts neither framing overhead nor a channel's own control messages, and it does not reset
  // when the channel closes.
  public long BufferedAmount
  {
    get
    {
      lock (_gate)
      {
        return _bufferedAmount;
      }
    }
  }

  // The threshold at which BufferedAmount counts as low, which the W3C attribute starts at zero.
  public long BufferedAmountLowThreshold
  {
    get
    {
      lock (_gate)
      {
        return _bufferedAmountLowThreshold;
      }
    }

    set
    {
      if (value < 0)
      {
        throw new ArgumentOutOfRangeException(nameof(value), "The buffered amount low threshold cannot be negative.");
      }

      lock (_gate)
      {
        _bufferedAmountLowThreshold = value;
      }
    }
  }

  public ushort Id { get; }

  public string Label { get; }

  // The lifetime in milliseconds a timed channel gives each message, or null for the other kinds.
  public ushort? MaxPacketLifeTime { get; }

  // The retransmission count a rexmit channel gives each message, or null for the other kinds.
  public ushort? MaxRetransmits { get; }

  public bool Negotiated { get; }

  public bool Ordered { get; }

  public string Protocol { get; }

  public RTCDataChannelState ReadyState
  {
    get
    {
      lock (_gate)
      {
        return _readyState;
      }
    }
  }

  // Sends binary data. The W3C send() method throws unless the channel is open.
  public void Send(ReadOnlyMemory<byte> data)
  {
    EnsureOpen();
    if (data.Length > _maximumMessageSize)
    {
      throw new ArgumentOutOfRangeException(nameof(data), $"A data channel message cannot be longer than {_maximumMessageSize} bytes.");
    }

    ReserveBytes(data.Length);

    // RFC 8831 section 6.6 sends one zero byte under an empty identifier, because SCTP carries no
    // empty user message. The W3C bufferedAmount counts application bytes, so an empty message
    // adds nothing to it.
    if (data.IsEmpty)
    {
      _association.Send(Id, WebRtcPayloadProtocolIdentifier.BinaryEmpty, new byte[] { 0 }, Ordered, _policy);
      return;
    }

    HandOff(data, WebRtcPayloadProtocolIdentifier.Binary);
  }

  // Sends text, which travels as UTF-8 under the string identifier of RFC 8831 section 8.
  public void Send(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    EnsureOpen();
    var payload = Encoding.UTF8.GetBytes(text);
    if (payload.Length > _maximumMessageSize)
    {
      throw new ArgumentOutOfRangeException(nameof(text), $"A data channel message cannot be longer than {_maximumMessageSize} bytes.");
    }

    ReserveBytes(payload.Length);

    if (payload.Length == 0)
    {
      _association.Send(Id, WebRtcPayloadProtocolIdentifier.StringEmpty, new byte[] { 0 }, Ordered, _policy);
      return;
    }

    HandOff(payload, WebRtcPayloadProtocolIdentifier.String);
  }

  internal void Deliver(RTCDataChannelMessage message)
  {
    MessageReceived?.Invoke(message);
  }

  internal void MarkClosed()
  {
    lock (_gate)
    {
      if (_readyState == RTCDataChannelState.Closed)
      {
        return;
      }

      _readyState = RTCDataChannelState.Closed;
    }

    Closed?.Invoke();
  }

  internal void MarkOpen()
  {
    lock (_gate)
    {
      if (_readyState != RTCDataChannelState.Connecting)
      {
        return;
      }

      _readyState = RTCDataChannelState.Open;
    }

    Opened?.Invoke();
  }

  // Takes the bytes the association no longer holds off the count, and fires the low event when
  // the count crosses the threshold from above.
  internal void RemoveBufferedBytes(long bytes)
  {
    bool fire;
    lock (_gate)
    {
      var previous = _bufferedAmount;
      _bufferedAmount = previous - bytes;
      fire = previous > _bufferedAmountLowThreshold && _bufferedAmount <= _bufferedAmountLowThreshold;
    }

    if (fire)
    {
      BufferedAmountLow?.Invoke();
    }
  }

  private static SctpReliabilityPolicy ToPolicy(DataChannelOptions options)
  {
    if (options.MaxRetransmits is { } retransmissions)
    {
      return new SctpReliabilityPolicy { MaximumRetransmissions = retransmissions };
    }

    if (options.MaxPacketLifeTime is { } lifetime)
    {
      return new SctpReliabilityPolicy { Lifetime = TimeSpan.FromMilliseconds(lifetime) };
    }

    return SctpReliabilityPolicy.Reliable;
  }

  private void EnsureOpen()
  {
    lock (_gate)
    {
      if (_readyState != RTCDataChannelState.Open)
      {
        throw new InvalidOperationException("A data channel message can be sent only while the channel is open.");
      }
    }
  }

  // Hands one message to the association whose bytes ReserveBytes already counted.
  private void HandOff(ReadOnlyMemory<byte> payload, uint payloadProtocolIdentifier)
  {
    try
    {
      _association.Send(Id, payloadProtocolIdentifier, payload, Ordered, _policy);
    }
    catch
    {
      // The W3C algorithm counts only the data the transport took, and a count that never went out
      // crosses no threshold on its way back down.
      lock (_gate)
      {
        _bufferedAmount -= payload.Length;
      }

      throw;
    }
  }

  // Takes the message's bytes into the count, which is the check that send() makes against the
  // queue limit. One acquisition covers both, so two concurrent sends cannot each see room and
  // together pass the limit, and the count rises before the association takes the message so an
  // acknowledgement that arrives first cannot drive it negative.
  private void ReserveBytes(int bytes)
  {
    lock (_gate)
    {
      if (_bufferedAmount + bytes > MaxSendQueueSize)
      {
        throw new RTCDataChannelSendQueueFullException($"A data channel cannot queue more than {MaxSendQueueSize} bytes.");
      }

      _bufferedAmount += bytes;
    }
  }
}
