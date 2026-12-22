using System.Buffers.Binary;

namespace ControlR.WebRtc.Sctp;

// The error causes of RFC 9260 section 3.3.10, which use the type-length-value framing of
// section 3.2.1.
internal static class SctpErrorCause
{
  public const int HeaderLength = 4;

  public static int Write(Span<byte> destination, SctpErrorCauseCode code, ReadOnlySpan<byte> information)
  {
    var length = HeaderLength + information.Length;
    if (length > ushort.MaxValue)
    {
      throw new ArgumentOutOfRangeException(nameof(information), "An error cause cannot be longer than 65535 bytes.");
    }

    BinaryPrimitives.WriteUInt16BigEndian(destination, (ushort)code);
    BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)length);
    information.CopyTo(destination[HeaderLength..]);
    var padded = SctpPacketCodec.PaddedLength(length);
    destination[length..padded].Clear();
    return padded;
  }

  public static int WriteInvalidStreamIdentifier(Span<byte> destination, ushort streamId)
  {
    // RFC 9260 section 3.3.10.1 puts the identifier first and zeroes the reserved half.
    Span<byte> information = stackalloc byte[4];
    information.Clear();
    BinaryPrimitives.WriteUInt16BigEndian(information, streamId);
    return Write(destination, SctpErrorCauseCode.InvalidStreamIdentifier, information);
  }

  public static int WriteMissingMandatoryParameter(Span<byte> destination, ReadOnlySpan<ushort> parameterTypes)
  {
    var information = new byte[4 + (parameterTypes.Length * 2)];
    BinaryPrimitives.WriteUInt32BigEndian(information, (uint)parameterTypes.Length);
    for (var index = 0; index < parameterTypes.Length; index++)
    {
      BinaryPrimitives.WriteUInt16BigEndian(information.AsSpan(4 + (index * 2)), parameterTypes[index]);
    }

    return Write(destination, SctpErrorCauseCode.MissingMandatoryParameter, information);
  }

  public static int WriteNoUserData(Span<byte> destination, uint tsn)
  {
    Span<byte> information = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(information, tsn);
    return Write(destination, SctpErrorCauseCode.NoUserData, information);
  }

  public static int WriteProtocolViolation(Span<byte> destination, ReadOnlySpan<byte> information)
  {
    return Write(destination, SctpErrorCauseCode.ProtocolViolation, information);
  }

  public static int WriteStaleCookie(Span<byte> destination, uint measureOfStalenessMicroseconds)
  {
    Span<byte> information = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(information, measureOfStalenessMicroseconds);
    return Write(destination, SctpErrorCauseCode.StaleCookie, information);
  }

  public static int WriteUnrecognizedChunkType(Span<byte> destination, ReadOnlySpan<byte> chunk)
  {
    return Write(destination, SctpErrorCauseCode.UnrecognizedChunkType, chunk);
  }

  public static int WriteUserInitiatedAbort(Span<byte> destination, ReadOnlySpan<byte> reason)
  {
    return Write(destination, SctpErrorCauseCode.UserInitiatedAbort, reason);
  }
}
