using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace ControlR.WebRtc.Stun;

// An attribute as it appears on the wire. The padded value is stored rather than recomputed
// because the RFC 5769 section 2.1 vector pads USERNAME with 0x20 bytes and its HMAC covers
// those bytes. Receivers must ignore padding content per RFC 8489 section 8.
public sealed class StunAttribute
{
  public StunAttribute(ushort type, int length, ReadOnlyMemory<byte> paddedValue)
  {
    ArgumentOutOfRangeException.ThrowIfNegative(length);
    if (paddedValue.Length != RoundUpTo4(length))
    {
      throw new ArgumentException("The padded value must be the logical length rounded up to a multiple of four. RFC 8489 section 8.", nameof(paddedValue));
    }

    Type = type;
    Length = length;

    // A copy, so later mutation of the caller's buffer cannot change the attribute value.
    PaddedValue = paddedValue.ToArray();
  }

  public int Length { get; }
  public ReadOnlyMemory<byte> PaddedValue { get; }
  public ushort Type { get; }

  // RFC 8656 section 18.1: the channel number, then two reserved bytes that are zero on the wire.
  public static StunAttribute ChannelNumber(ushort channel)
  {
    var bytes = new byte[4];
    BinaryPrimitives.WriteUInt16BigEndian(bytes, channel);
    return new StunAttribute(StunAttributeType.ChannelNumber, 4, bytes);
  }

  public static StunAttribute Create(ushort type, ReadOnlySpan<byte> value)
  {
    var padded = new byte[RoundUpTo4(value.Length)];
    value.CopyTo(padded);
    return new StunAttribute(type, value.Length, padded);
  }

  public static StunAttribute Create(ushort type, string value)
  {
    return Create(type, Encoding.UTF8.GetBytes(value));
  }

  public static StunAttribute Create(ushort type, uint value)
  {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    return new StunAttribute(type, 4, bytes.ToArray());
  }

  public static StunAttribute Create(ushort type, ulong value)
  {
    Span<byte> bytes = stackalloc byte[8];
    BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
    return new StunAttribute(type, 8, bytes.ToArray());
  }

  public static StunAttribute ErrorCode(int code, string reasonPhrase)
  {
    ArgumentNullException.ThrowIfNull(reasonPhrase);
    if (code is < 300 or > 699)
    {
      throw new ArgumentOutOfRangeException(nameof(code), "STUN error codes are 300 to 699. RFC 8489 section 14.8.");
    }

    if (reasonPhrase.Length >= 128)
    {
      throw new ArgumentOutOfRangeException(nameof(reasonPhrase), "An ERROR-CODE reason phrase is under 128 characters. RFC 8489 section 14.8.");
    }

    var reason = Encoding.UTF8.GetBytes(reasonPhrase);
    var length = 4 + reason.Length;
    var padded = new byte[RoundUpTo4(length)];
    padded[2] = (byte)(code / 100);
    padded[3] = (byte)(code % 100);
    reason.CopyTo(padded, 4);
    return new StunAttribute(StunAttributeType.ErrorCode, length, padded);
  }

  // RFC 8656 section 18.8: protocol 17 for UDP, then 24 reserved bits that are zero on the wire.
  public static StunAttribute RequestedTransport()
  {
    return new StunAttribute(StunAttributeType.RequestedTransport, 4, new byte[] { 17, 0, 0, 0 });
  }

  public static StunAttribute XorMappedAddress(IPEndPoint endpoint, ReadOnlySpan<byte> transactionId)
  {
    return StunAddress.CreateXorMappedAddress(endpoint, transactionId);
  }

  public static StunAttribute XorPeerAddress(IPEndPoint endpoint, ReadOnlySpan<byte> transactionId)
  {
    return StunAddress.CreateXorAddress(StunAttributeType.XorPeerAddress, endpoint, transactionId);
  }

  internal static int RoundUpTo4(int length)
  {
    return (length + 3) & ~3;
  }
}
