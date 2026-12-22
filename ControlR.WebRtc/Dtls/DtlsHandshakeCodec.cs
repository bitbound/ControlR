using System.Buffers.Binary;

namespace ControlR.WebRtc.Dtls;

internal static class DtlsHandshakeCodec
{
  // RFC 6347 section 4.2.2 puts message_seq, fragment_offset, and fragment_length before the body.
  public const int HeaderLength = 12;

  // Caps what a peer can make this side buffer for one handshake message.
  public const int MaxMessageLength = 1 << 16;

  public static int Encode(Span<byte> destination, DtlsHandshakeType type, ushort messageSequence, int fragmentOffset, ReadOnlySpan<byte> fragment, int messageLength)
  {
    destination[0] = (byte)type;
    WriteUInt24(destination[1..], messageLength);
    BinaryPrimitives.WriteUInt16BigEndian(destination[4..], messageSequence);
    WriteUInt24(destination[6..], fragmentOffset);
    WriteUInt24(destination[9..], fragment.Length);
    fragment.CopyTo(destination[HeaderLength..]);
    return HeaderLength + fragment.Length;
  }

  // RFC 5246 section 7.4 numbers the messages 0 to 2 and 11 to 16 and 20. RFC 6347 section
  // 4.2.1 adds hello_verify_request(3). Nothing else is a handshake message this stack reads.
  public static bool IsHandshakeType(byte value)
  {
    return value is <= 3 or >= 11 and <= 16 or 20;
  }

  // Reads the first handshake fragment of a record's payload. The next one starts at consumed.
  public static bool TryRead(ReadOnlyMemory<byte> data, ulong recordSequence, out DtlsHandshakeFragment fragment, out int consumed)
  {
    fragment = default;
    consumed = 0;
    var span = data.Span;
    if (span.Length < HeaderLength || !IsHandshakeType(span[0]))
    {
      return false;
    }

    var length = ReadUInt24(span[1..]);
    var messageSequence = BinaryPrimitives.ReadUInt16BigEndian(span[4..]);
    var fragmentOffset = ReadUInt24(span[6..]);
    var fragmentLength = ReadUInt24(span[9..]);
    if (length > MaxMessageLength || fragmentLength > length - fragmentOffset || fragmentLength > span.Length - HeaderLength)
    {
      return false;
    }

    fragment = new DtlsHandshakeFragment(
        (DtlsHandshakeType)span[0],
        length,
        messageSequence,
        fragmentOffset,
        data.Slice(HeaderLength, fragmentLength),
        recordSequence);
    consumed = HeaderLength + fragmentLength;
    return true;
  }
  private static int ReadUInt24(ReadOnlySpan<byte> source)
  {
    return (source[0] << 16) | (source[1] << 8) | source[2];
  }

  private static void WriteUInt24(Span<byte> destination, int value)
  {
    destination[0] = (byte)(value >> 16);
    destination[1] = (byte)(value >> 8);
    destination[2] = (byte)value;
  }
}
