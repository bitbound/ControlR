namespace ControlR.WebRtc.Sctp;

// One user message queued for transmission. RFC 9260 section 6.9 splits a message into fragments
// that each carry their own TSN, and RFC 3758 section 3.5 rule A3 abandons every fragment of a
// message together, so the fragments share this.
internal sealed class SctpOutboundMessage
{
  public SctpOutboundMessage(
      SctpReliabilityPolicy policy,
      DateTimeOffset enqueuedAt,
      bool ordered,
      ushort streamId,
      ushort streamSequenceNumber)
  {
    Policy = policy;
    EnqueuedAt = enqueuedAt;
    Ordered = ordered;
    StreamId = streamId;
    StreamSequenceNumber = streamSequenceNumber;
    Outstanding = ordered;
  }

  // RFC 3758 section 3.4 calls a message abandoned once the sender decides never to send or
  // retransmit it again.
  public bool Abandoned { get; set; }

  public DateTimeOffset EnqueuedAt { get; }

  public bool Ordered { get; }

  // Whether the message still counts against the ordered messages a stream may have outstanding.
  public bool Outstanding { get; set; }

  public SctpReliabilityPolicy Policy { get; }

  public ushort StreamId { get; }

  public ushort StreamSequenceNumber { get; }
}
