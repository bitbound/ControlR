using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The common header and the chunk framing of RFC 9260 sections 3.1 and 3.2.
internal static class SctpPacketCodec
{
  public const int ChecksumOffset = 8;
  public const int ChunkHeaderLength = 4;
  public const int HeaderLength = 12;

  // RFC 9260 section 3.2 pads every chunk to a four byte boundary with at most three zero bytes.
  public static int PaddedLength(int length)
  {
    return (length + 3) & ~3;
  }

  // Reads a packet whose checksum is valid. RFC 9260 section 6.8 has a receiver discard a packet
  // whose checksum does not match, which the caller does by treating false as a silent drop.
  public static bool TryRead(ReadOnlyMemory<byte> datagram, out SctpPacket packet)
  {
    packet = default;
    if (datagram.Length < HeaderLength)
    {
      return false;
    }

    var span = datagram.Span;
    var checksum = BinaryPrimitives.ReadUInt32LittleEndian(span[ChecksumOffset..]);
    if (checksum != SctpCrc32c.ComputePacket(span))
    {
      return false;
    }

    packet = new SctpPacket(
        BinaryPrimitives.ReadUInt16BigEndian(span),
        BinaryPrimitives.ReadUInt16BigEndian(span[2..]),
        BinaryPrimitives.ReadUInt32BigEndian(span[4..]),
        datagram[HeaderLength..]);
    return true;
  }

  // Reads the first chunk of a chunk sequence. The next chunk starts at the consumed offset.
  public static bool TryReadChunk(ReadOnlyMemory<byte> remaining, out SctpChunk chunk, out int consumed)
  {
    chunk = default;
    consumed = 0;
    if (remaining.Length < ChunkHeaderLength)
    {
      return false;
    }

    var span = remaining.Span;
    var length = BinaryPrimitives.ReadUInt16BigEndian(span[2..]);

    // RFC 9260 section 6.10 has the receiver drop a chunk the packet is too short to hold.
    if (length < ChunkHeaderLength || length > remaining.Length)
    {
      return false;
    }

    // RFC 9260 section 3.2 pads every chunk to a four byte boundary, so a packet that ends inside
    // the padding is malformed unless the chunk itself ends the packet.
    var padded = PaddedLength(length);
    if (padded > remaining.Length && remaining.Length != length)
    {
      return false;
    }

    consumed = Math.Min(padded, remaining.Length);
    chunk = new SctpChunk((SctpChunkType)span[0], span[1], remaining.Slice(ChunkHeaderLength, length - ChunkHeaderLength));
    return true;
  }

  public static void WriteChecksum(Span<byte> packet)
  {
    BinaryPrimitives.WriteUInt32LittleEndian(packet[ChecksumOffset..], SctpCrc32c.ComputePacket(packet));
  }

  // Writes a chunk that carries nothing but a value, with its padding, and returns the number of
  // bytes written. COOKIE ECHO, COOKIE ACK, HEARTBEAT ACK, SHUTDOWN ACK, and SHUTDOWN COMPLETE
  // are all of this shape.
  public static int WriteChunk(Span<byte> destination, SctpChunkType type, byte flags, ReadOnlySpan<byte> value)
  {
    var length = ChunkHeaderLength + value.Length;
    if (length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(value), "A chunk cannot be longer than 65535 bytes.");
    }

    destination[0] = (byte)type;
    destination[1] = flags;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    value.CopyTo(destination[ChunkHeaderLength..]);
    var padded = PaddedLength(length);
    destination[length..padded].Clear();
    return padded;
  }

  // Writes the common header with a zeroed checksum and returns the number of bytes written.
  public static int WriteHeader(Span<byte> destination, ushort sourcePort, ushort destinationPort, uint verificationTag)
  {
    BinaryPrimitives.WriteUInt16BigEndian(destination, sourcePort);
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], destinationPort);
    BinaryPrimitives.WriteUInt32BigEndian(destination[4..], verificationTag);
    destination[ChecksumOffset..HeaderLength].Clear();
    return HeaderLength;
  }
}
