namespace ControlR.WebRtc.DataChannels;

// The RTCDataChannelInit dictionary of the W3C createDataChannel method, which RFC 8832 section
// 5.1 maps onto the channel type and the reliability parameter of a DATA_CHANNEL_OPEN message.
public sealed record DataChannelOptions
{
  // The W3C algorithm ignores the identifier unless the channel is negotiated in band.
  public ushort? Id { get; init; }

  public string Label { get; init; } = string.Empty;

  // RFC 8832 section 5.1 carries this as the lifetime in milliseconds of a timed channel.
  public ushort? MaxPacketLifeTime { get; init; }

  // RFC 8832 section 5.1 carries this as the retransmission count of a rexmit channel.
  public ushort? MaxRetransmits { get; init; }

  // A negotiated channel sends no DATA_CHANNEL_OPEN, and both peers create it with the same
  // identifier.
  public bool Negotiated { get; init; }

  public bool Ordered { get; init; } = true;

  // RFC 8831 section 6.4 recommends 256 for a channel of normal priority.
  public ushort Priority { get; init; } = 256;

  public string? Protocol { get; init; }
}
