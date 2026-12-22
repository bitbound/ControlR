using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The SHUTDOWN chunk of RFC 9260 section 3.3.8, which is eight bytes with no padding.
internal readonly struct SctpShutdownChunk
{
  public const int ValueLength = 4;

  public SctpShutdownChunk(uint cumulativeTsnAck)
  {
    CumulativeTsnAck = cumulativeTsnAck;
  }

  public uint CumulativeTsnAck { get; }

  // Writes the chunk and returns the number of bytes written.
  public static int Encode(Span<byte> destination, uint cumulativeTsnAck)
  {
    destination[0] = (byte)SctpChunkType.Shutdown;
    destination[1] = 0;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], SctpPacketCodec.ChunkHeaderLength + ValueLength);
    BinaryPrimitives.WriteUInt32BigEndian(destination[4..], cumulativeTsnAck);
    return SctpPacketCodec.ChunkHeaderLength + ValueLength;
  }

  public static bool TryParse(SctpChunk chunk, out SctpShutdownChunk shutdown)
  {
    shutdown = default;
    if (chunk.Type != SctpChunkType.Shutdown || chunk.Value.Length != ValueLength)
    {
      return false;
    }

    shutdown = new SctpShutdownChunk(BinaryPrimitives.ReadUInt32BigEndian(chunk.Value.Span));
    return true;
  }
}
