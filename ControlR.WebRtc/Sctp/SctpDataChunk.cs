using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The payload chunk of RFC 9260 section 3.3.1.
internal readonly struct SctpDataChunk
{
  public const byte BeginningFlag = 0x02;
  public const byte EndingFlag = 0x01;
  public const int FixedValueLength = 12;
  public const int HeaderLength = SctpPacketCodec.ChunkHeaderLength + FixedValueLength;
  public const byte ImmediateFlag = 0x08;
  public const byte UnorderedFlag = 0x04;

  public SctpDataChunk(
      uint tsn,
      ushort streamId,
      ushort streamSequenceNumber,
      uint payloadProtocolIdentifier,
      ReadOnlyMemory<byte> payload,
      byte flags)
  {
    Tsn = tsn;
    StreamId = streamId;
    StreamSequenceNumber = streamSequenceNumber;
    PayloadProtocolIdentifier = payloadProtocolIdentifier;
    Payload = payload;
    Flags = flags;
  }

  public bool Beginning => (Flags & BeginningFlag) != 0;

  public bool Ending => (Flags & EndingFlag) != 0;

  public byte Flags { get; }

  public bool Immediate => (Flags & ImmediateFlag) != 0;

  public ReadOnlyMemory<byte> Payload { get; }

  public uint PayloadProtocolIdentifier { get; }

  public ushort StreamId { get; }

  public ushort StreamSequenceNumber { get; }

  public uint Tsn { get; }

  public bool Unordered => (Flags & UnorderedFlag) != 0;

  // Writes the chunk with its padding and returns the number of bytes written.
  public static int Encode(
      Span<byte> destination,
      uint tsn,
      ushort streamId,
      ushort streamSequenceNumber,
      uint payloadProtocolIdentifier,
      ReadOnlySpan<byte> payload,
      bool beginning,
      bool ending,
      bool unordered)
  {
    var length = HeaderLength + payload.Length;
    if (length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(payload), "A DATA chunk cannot be longer than 65535 bytes.");
    }

    var flags = (byte)((beginning ? BeginningFlag : 0)
        | (ending ? EndingFlag : 0)
        | (unordered ? UnorderedFlag : 0));

    destination[0] = (byte)SctpChunkType.Data;
    destination[1] = flags;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    BinaryPrimitives.WriteUInt32BigEndian(destination[4..], tsn);
    BinaryPrimitives.WriteUInt16BigEndian(destination[8..], streamId);
    BinaryPrimitives.WriteUInt16BigEndian(destination[10..], streamSequenceNumber);
    BinaryPrimitives.WriteUInt32BigEndian(destination[12..], payloadProtocolIdentifier);
    payload.CopyTo(destination[HeaderLength..]);
    var padded = SctpPacketCodec.PaddedLength(length);
    destination[length..padded].Clear();
    return padded;
  }

  public static bool TryParse(SctpChunk chunk, out SctpDataChunk data)
  {
    data = default;
    if (chunk.Type != SctpChunkType.Data || chunk.Value.Length < FixedValueLength)
    {
      return false;
    }

    var value = chunk.Value.Span;
    data = new SctpDataChunk(
        BinaryPrimitives.ReadUInt32BigEndian(value),
        BinaryPrimitives.ReadUInt16BigEndian(value[4..]),
        BinaryPrimitives.ReadUInt16BigEndian(value[6..]),
        BinaryPrimitives.ReadUInt32BigEndian(value[8..]),
        chunk.Value[FixedValueLength..],
        chunk.Flags);
    return true;
  }
}
