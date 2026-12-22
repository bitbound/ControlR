using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The INIT chunk of RFC 9260 section 3.3.2 and the INIT ACK chunk of section 3.3.3, which share
// their fixed fields and differ only in their parameters.
internal readonly struct SctpInitChunk
{
  public const int FixedValueLength = 16;

  public SctpInitChunk(
      uint initiateTag,
      uint advertisedReceiverWindowCredit,
      ushort outboundStreams,
      ushort inboundStreams,
      uint initialTsn,
      ReadOnlyMemory<byte> parameters)
  {
    InitiateTag = initiateTag;
    AdvertisedReceiverWindowCredit = advertisedReceiverWindowCredit;
    OutboundStreams = outboundStreams;
    InboundStreams = inboundStreams;
    InitialTsn = initialTsn;
    Parameters = parameters;
  }

  public uint AdvertisedReceiverWindowCredit { get; }

  public ushort InboundStreams { get; }

  public uint InitialTsn { get; }

  public uint InitiateTag { get; }

  public ushort OutboundStreams { get; }

  public ReadOnlyMemory<byte> Parameters { get; }

  // Writes the chunk with its parameters and padding and returns the number of bytes written.
  public static int Encode(
      Span<byte> destination,
      SctpChunkType type,
      uint initiateTag,
      uint advertisedReceiverWindowCredit,
      ushort outboundStreams,
      ushort inboundStreams,
      uint initialTsn,
      ReadOnlySpan<byte> parameters)
  {
    var length = SctpPacketCodec.ChunkHeaderLength + FixedValueLength + parameters.Length;
    if (length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(parameters), "An INIT chunk cannot be longer than 65535 bytes.");
    }

    destination[0] = (byte)type;
    destination[1] = 0;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    BinaryPrimitives.WriteUInt32BigEndian(destination[4..], initiateTag);
    BinaryPrimitives.WriteUInt32BigEndian(destination[8..], advertisedReceiverWindowCredit);
    BinaryPrimitives.WriteUInt16BigEndian(destination[12..], outboundStreams);
    BinaryPrimitives.WriteUInt16BigEndian(destination[14..], inboundStreams);
    BinaryPrimitives.WriteUInt32BigEndian(destination[16..], initialTsn);
    parameters.CopyTo(destination[(SctpPacketCodec.ChunkHeaderLength + FixedValueLength)..]);
    var padded = SctpPacketCodec.PaddedLength(length);
    destination[length..padded].Clear();
    return padded;
  }

  public static bool TryParse(SctpChunk chunk, out SctpInitChunk init)
  {
    init = default;
    if (chunk.Type is not (SctpChunkType.Init or SctpChunkType.InitAcknowledgement)
        || chunk.Value.Length < FixedValueLength)
    {
      return false;
    }

    var value = chunk.Value.Span;
    init = new SctpInitChunk(
        BinaryPrimitives.ReadUInt32BigEndian(value),
        BinaryPrimitives.ReadUInt32BigEndian(value[4..]),
        BinaryPrimitives.ReadUInt16BigEndian(value[8..]),
        BinaryPrimitives.ReadUInt16BigEndian(value[10..]),
        BinaryPrimitives.ReadUInt32BigEndian(value[12..]),
        chunk.Value[FixedValueLength..]);
    return true;
  }
}
