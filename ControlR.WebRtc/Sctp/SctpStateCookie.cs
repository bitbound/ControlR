using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ControlR.WebRtc.Sctp;

// The state cookie of RFC 9260 sections 5.1.3 to 5.1.5, with an HMAC-SHA256 over its body so a
// cookie the association never issued is discarded before any state is created.
internal static class SctpStateCookie
{
  private const int BodyLength = 49;
  private const int MacLength = 32;
  private const byte Version = 1;

  public static int Length => BodyLength + MacLength;

  public static byte[] Create(byte[] secret, in SctpCookieContents contents)
  {
    ArgumentNullException.ThrowIfNull(secret);
    var cookie = new byte[Length];
    var body = cookie.AsSpan(0, BodyLength);
    body[0] = Version;
    BinaryPrimitives.WriteInt64BigEndian(body[1..], contents.CreatedAtUnixMilliseconds);
    BinaryPrimitives.WriteUInt32BigEndian(body[9..], contents.LifespanMilliseconds);
    BinaryPrimitives.WriteUInt32BigEndian(body[13..], contents.CreatorTag);
    BinaryPrimitives.WriteUInt32BigEndian(body[17..], contents.CreatorInitialTsn);
    BinaryPrimitives.WriteUInt16BigEndian(body[21..], contents.CreatorOutboundStreams);
    BinaryPrimitives.WriteUInt16BigEndian(body[23..], contents.CreatorInboundStreams);
    BinaryPrimitives.WriteUInt32BigEndian(body[25..], contents.CreatorReceiveWindow);
    BinaryPrimitives.WriteUInt16BigEndian(body[29..], contents.CreatorPort);
    BinaryPrimitives.WriteUInt32BigEndian(body[31..], contents.InitiatorTag);
    BinaryPrimitives.WriteUInt32BigEndian(body[35..], contents.InitiatorInitialTsn);
    BinaryPrimitives.WriteUInt16BigEndian(body[39..], contents.InitiatorOutboundStreams);
    BinaryPrimitives.WriteUInt16BigEndian(body[41..], contents.InitiatorInboundStreams);
    BinaryPrimitives.WriteUInt32BigEndian(body[43..], contents.InitiatorReceiveWindow);
    BinaryPrimitives.WriteUInt16BigEndian(body[47..], contents.InitiatorPort);
    HMACSHA256.HashData(secret, body, cookie.AsSpan(BodyLength));
    return cookie;
  }

  // Returns false when the cookie is malformed or its MAC does not match, which RFC 9260 section
  // 5.1.5 has the receiver discard silently. A cookie that authenticated but aged past its
  // lifespan comes back with expired set, and the caller answers with a Stale Cookie error.
  public static bool TryVerify(
      byte[] secret,
      ReadOnlySpan<byte> cookie,
      long nowUnixMilliseconds,
      out SctpCookieContents contents,
      out bool expired,
      out uint stalenessMicroseconds)
  {
    contents = default;
    expired = false;
    stalenessMicroseconds = 0;
    ArgumentNullException.ThrowIfNull(secret);
    if (cookie.Length != Length || cookie[0] != Version)
    {
      return false;
    }

    Span<byte> mac = stackalloc byte[MacLength];
    HMACSHA256.HashData(secret, cookie[..BodyLength], mac);
    if (!CryptographicOperations.FixedTimeEquals(mac, cookie[BodyLength..]))
    {
      return false;
    }

    var body = cookie[..BodyLength];
    var createdAt = BinaryPrimitives.ReadInt64BigEndian(body[1..]);
    var lifespan = BinaryPrimitives.ReadUInt32BigEndian(body[9..]);
    contents = new SctpCookieContents(
        BinaryPrimitives.ReadUInt32BigEndian(body[13..]),
        BinaryPrimitives.ReadUInt32BigEndian(body[17..]),
        BinaryPrimitives.ReadUInt16BigEndian(body[21..]),
        BinaryPrimitives.ReadUInt16BigEndian(body[23..]),
        BinaryPrimitives.ReadUInt32BigEndian(body[25..]),
        BinaryPrimitives.ReadUInt16BigEndian(body[29..]),
        BinaryPrimitives.ReadUInt32BigEndian(body[31..]),
        BinaryPrimitives.ReadUInt32BigEndian(body[35..]),
        BinaryPrimitives.ReadUInt16BigEndian(body[39..]),
        BinaryPrimitives.ReadUInt16BigEndian(body[41..]),
        BinaryPrimitives.ReadUInt32BigEndian(body[43..]),
        BinaryPrimitives.ReadUInt16BigEndian(body[47..]),
        createdAt,
        lifespan);

    var age = nowUnixMilliseconds - createdAt;
    if (age > lifespan)
    {
      expired = true;
      stalenessMicroseconds = (uint)Math.Min(uint.MaxValue, Math.Max(0, (age - lifespan) * 1000));
    }

    return true;
  }
}
