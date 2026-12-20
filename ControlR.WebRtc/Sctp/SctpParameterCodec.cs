using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The type-length-value framing of RFC 9260 section 3.2.1.
internal static class SctpParameterCodec
{
  public const int HeaderLength = 4;

  public static bool TryRead(ReadOnlyMemory<byte> remaining, out SctpParameter parameter, out int consumed)
  {
    parameter = default;
    consumed = 0;
    if (remaining.Length < HeaderLength)
    {
      return false;
    }

    var span = remaining.Span;
    var length = BinaryPrimitives.ReadUInt16BigEndian(span[2..]);
    if (length < HeaderLength || length > remaining.Length)
    {
      return false;
    }

    consumed = Math.Min(SctpPacketCodec.PaddedLength(length), remaining.Length);
    parameter = new SctpParameter(
        (SctpParameterType)BinaryPrimitives.ReadUInt16BigEndian(span),
        remaining.Slice(HeaderLength, length - HeaderLength));
    return true;
  }

  // Writes the parameter with its padding and returns the number of bytes written.
  public static int Write(Span<byte> destination, SctpParameterType type, ReadOnlySpan<byte> value)
  {
    var length = HeaderLength + value.Length;
    BinaryPrimitives.WriteUInt16BigEndian(destination, (ushort)type);
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    value.CopyTo(destination[HeaderLength..]);
    var padded = SctpPacketCodec.PaddedLength(length);
    destination[length..padded].Clear();
    return padded;
  }
}
