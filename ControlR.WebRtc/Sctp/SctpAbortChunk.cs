using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The ABORT chunk of RFC 9260 section 3.3.7, whose T bit marks a reflected verification tag.
internal readonly struct SctpAbortChunk
{
  public const byte ReflectedTagFlag = 0x01;

  public SctpAbortChunk(bool reflectsVerificationTag, ReadOnlyMemory<byte> causes)
  {
    ReflectsVerificationTag = reflectsVerificationTag;
    Causes = causes;
  }

  public ReadOnlyMemory<byte> Causes { get; }

  public bool ReflectsVerificationTag { get; }

  // Writes the chunk with its padding and returns the number of bytes written.
  public static int Encode(Span<byte> destination, bool reflectsVerificationTag, ReadOnlySpan<byte> causes)
  {
    var length = SctpPacketCodec.ChunkHeaderLength + causes.Length;
    if (length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(causes), "An ABORT chunk cannot be longer than 65535 bytes.");
    }

    destination[0] = (byte)SctpChunkType.Abort;
    destination[1] = reflectsVerificationTag ? ReflectedTagFlag : (byte)0;
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    causes.CopyTo(destination[SctpPacketCodec.ChunkHeaderLength..]);
    var padded = SctpPacketCodec.PaddedLength(length);
    destination[length..padded].Clear();
    return padded;
  }

  public static bool TryParse(SctpChunk chunk, out SctpAbortChunk abort)
  {
    abort = default;
    if (chunk.Type != SctpChunkType.Abort)
    {
      return false;
    }

    abort = new SctpAbortChunk((chunk.Flags & ReflectedTagFlag) != 0, chunk.Value);
    return true;
  }
}
