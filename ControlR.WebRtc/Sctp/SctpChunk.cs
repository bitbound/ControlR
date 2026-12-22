namespace ControlR.WebRtc.Sctp;

// One chunk of an SCTP packet. The value holds the bytes after the four header bytes and before
// the padding that rounds the chunk to a four byte boundary.
internal readonly struct SctpChunk
{
  public SctpChunk(SctpChunkType type, byte flags, ReadOnlyMemory<byte> value)
  {
    Type = type;
    Flags = flags;
    Value = value;
  }

  public byte Flags { get; }

  // RFC 9260 section 3.2 counts the header in the chunk length and leaves the padding out of it.
  public int Length => SctpPacketCodec.ChunkHeaderLength + Value.Length;

  public SctpChunkType Type { get; }

  public ReadOnlyMemory<byte> Value { get; }
}
