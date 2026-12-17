using System.Text;
using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.DataChannels;

// One data channel of the W3C RTCDataChannel, which RFC 8831 section 6.4 realizes as a pair of
// SCTP streams that share one stream identifier.
public sealed class RTCDataChannel
{
  private readonly SctpAssociation _association;
  private readonly object _gate = new();
  private readonly uint _maximumMessageSize;

  private RTCDataChannelState _readyState;

  internal RTCDataChannel(
      SctpAssociation association,
      ushort id,
      string label,
      string protocol,
      bool ordered,
      uint maximumMessageSize,
      RTCDataChannelState readyState)
  {
    _association = association;
    _maximumMessageSize = maximumMessageSize;
    Id = id;
    Label = label;
    Protocol = protocol;
    Ordered = ordered;
    _readyState = readyState;
  }

  // Fires when the channel has closed, which happens when the SCTP association ends.
  public event Action? Closed;

  // Fires for each message the peer sent on this channel.
  public event Action<RTCDataChannelMessage>? MessageReceived;

  // Fires when the peer acknowledged DATA_CHANNEL_OPEN. A channel the peer opened is delivered
  // already open, so this event fires only for a channel this endpoint created.
  public event Action? Opened;

  public ushort Id { get; }

  public string Label { get; }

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

    // RFC 8831 section 6.6 sends one zero byte under an empty identifier, because SCTP carries no
    // empty user message.
    if (data.IsEmpty)
    {
      _association.Send(Id, WebRtcPayloadProtocolIdentifier.BinaryEmpty, new byte[] { 0 }, Ordered);
      return;
    }

    _association.Send(Id, WebRtcPayloadProtocolIdentifier.Binary, data, Ordered);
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

    if (payload.Length == 0)
    {
      _association.Send(Id, WebRtcPayloadProtocolIdentifier.StringEmpty, new byte[] { 0 }, Ordered);
      return;
    }

    _association.Send(Id, WebRtcPayloadProtocolIdentifier.String, payload, Ordered);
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
}
