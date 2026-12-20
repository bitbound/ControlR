namespace ControlR.WebRtc.Sctp;

// One DATA chunk queued for transmission, with the bookkeeping the retransmission rules of
// RFC 9260 sections 6.2.1 and 7.2.4 need.
internal sealed class SctpOutboundChunk
{
  public SctpOutboundChunk(
      uint tsn,
      ushort streamId,
      ushort streamSequenceNumber,
      uint payloadProtocolIdentifier,
      ReadOnlyMemory<byte> payload,
      bool beginning,
      bool ending,
      bool unordered,
      SctpOutboundMessage message)
  {
    Tsn = tsn;
    StreamId = streamId;
    StreamSequenceNumber = streamSequenceNumber;
    PayloadProtocolIdentifier = payloadProtocolIdentifier;
    Payload = payload;
    Beginning = beginning;
    Ending = ending;
    Unordered = unordered;
    Message = message;
  }

  // Set once a gap acknowledgement block covers the chunk. The chunk stays in the queue until
  // the cumulative point passes it.
  public bool Acknowledged { get; set; }

  public bool Beginning { get; }

  public int ChunkLength => SctpDataChunk.HeaderLength + Payload.Length;

  public bool Ending { get; }

  // RFC 9260 section 7.2.4 makes a fast retransmitted chunk ineligible for another one.
  public bool FastRetransmitted { get; set; }

  public DateTimeOffset? FirstSentAt { get; set; }

  public DateTimeOffset? LastSentAt { get; set; }

  public bool MarkedForRetransmission { get; set; }

  // The user message this fragment belongs to, which carries the PR-SCTP policy of RFC 3758.
  public SctpOutboundMessage Message { get; }

  public int MissIndications { get; set; }

  public ReadOnlyMemory<byte> Payload { get; }

  public uint PayloadProtocolIdentifier { get; }

  // RFC 7496 section 3.1 counts every retransmission of a chunk, fast or timer based.
  public int Retransmissions { get; set; }

  public bool Retransmitted { get; set; }

  public bool Sent { get; set; }

  public ushort StreamId { get; }

  public ushort StreamSequenceNumber { get; }

  public uint Tsn { get; }

  public bool Unordered { get; }

  public int WireLength => SctpPacketCodec.PaddedLength(ChunkLength);
}
