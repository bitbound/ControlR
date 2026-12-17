using System.Buffers.Binary;

namespace ControlR.WebRtc.Dtls;

internal static class DtlsRecordCodec
{

  // RFC 7983 section 7 routes a datagram whose first byte is 20 through 63 to DTLS.
  public const byte FirstDtlsByte = 20;

  // RFC 6347 section 4.1 gives type, version, epoch, sequence number, and length thirteen bytes.
  public const int HeaderLength = 13;
  public const byte LastDtlsByte = 63;

  // RFC 6347 section 4.1 caps the length field at 2^14. RFC 5246 section 6.2.3 allows 2048
  // bytes more once the record is encrypted.
  public const int MaxCiphertextLength = (1 << 14) + 2048;
  public const int MaxPlaintextLength = 1 << 14;

  public static byte[] Encode(DtlsContentType type, ushort epoch, ulong sequenceNumber, ReadOnlySpan<byte> fragment)
  {
    var datagram = new byte[HeaderLength + fragment.Length];
    Encode(datagram, type, epoch, sequenceNumber, fragment);
    return datagram;
  }

  // Returns the number of bytes written.
  public static int Encode(Span<byte> destination, DtlsContentType type, ushort epoch, ulong sequenceNumber, ReadOnlySpan<byte> fragment)
  {
    WriteHeader(destination, type, epoch, sequenceNumber, fragment.Length);
    fragment.CopyTo(destination[HeaderLength..]);
    return HeaderLength + fragment.Length;
  }

  public static bool IsDtlsDatagram(ReadOnlySpan<byte> datagram)
  {
    return !datagram.IsEmpty && datagram[0] is >= FirstDtlsByte and <= LastDtlsByte;
  }

  // Reads the first record of a datagram. The next record starts at the consumed offset.
  public static bool TryRead(ReadOnlyMemory<byte> datagram, out DtlsRecord record, out int consumed)
  {
    record = default;
    consumed = 0;
    var span = datagram.Span;
    if (span.Length < HeaderLength)
    {
      return false;
    }

    var type = (DtlsContentType)span[0];
    if (type is not (DtlsContentType.ChangeCipherSpec or DtlsContentType.Alert or DtlsContentType.Handshake or DtlsContentType.ApplicationData))
    {
      return false;
    }

    // RFC 6347 section 4.2.1 has a server label the HelloVerifyRequest DTLS 1.0, so both labels parse here.
    var version = BinaryPrimitives.ReadUInt16BigEndian(span[1..]);
    if (version != DtlsVersion.Dtls12 && version != DtlsVersion.Dtls10)
    {
      return false;
    }

    var epoch = BinaryPrimitives.ReadUInt16BigEndian(span[3..]);
    ulong sequenceNumber = 0;
    for (var i = 0; i < 6; i++)
    {
      sequenceNumber = (sequenceNumber << 8) | span[5 + i];
    }

    var length = BinaryPrimitives.ReadUInt16BigEndian(span[11..]);
    if (length > MaxCiphertextLength || span.Length - HeaderLength < length)
    {
      return false;
    }

    record = new DtlsRecord(type, version, epoch, sequenceNumber, datagram.Slice(HeaderLength, length));
    consumed = HeaderLength + length;
    return true;
  }

  public static void WriteHeader(Span<byte> destination, DtlsContentType type, ushort epoch, ulong sequenceNumber, int length)
  {
    destination[0] = (byte)type;
    destination[1] = DtlsVersion.Major;
    destination[2] = DtlsVersion.Minor;
    BinaryPrimitives.WriteUInt16BigEndian(destination[3..], epoch);
    for (var i = 0; i < 6; i++)
    {
      destination[5 + i] = (byte)(sequenceNumber >> (40 - (i * 8)));
    }

    BinaryPrimitives.WriteUInt16BigEndian(destination[11..], (ushort)length);
  }
}
