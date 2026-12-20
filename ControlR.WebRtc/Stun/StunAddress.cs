using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace ControlR.WebRtc.Stun;

// MAPPED-ADDRESS and the three XOR address attributes, RFC 8489 sections 14.1 and 14.2 and
// RFC 8656 sections 18.3 and 18.5. The XOR key is the magic cookie for IPv4 and the magic
// cookie followed by the transaction ID for IPv6, each applied to the address in network byte
// order.
internal static class StunAddress
{
  private const ushort FamilyIpv4 = 0x0001;
  private const ushort FamilyIpv6 = 0x0002;

  internal static StunAttribute CreateXorAddress(ushort type, IPEndPoint endpoint, ReadOnlySpan<byte> transactionId)
  {
    if (transactionId.Length != 12)
    {
      throw new ArgumentException("The transaction id must be 96 bits. RFC 8489 section 5.", nameof(transactionId));
    }

    var family = endpoint.AddressFamily switch
    {
      AddressFamily.InterNetwork => FamilyIpv4,
      AddressFamily.InterNetworkV6 => FamilyIpv6,
      _ => throw new ArgumentException("Only IPv4 and IPv6 endpoints fit an address attribute. RFC 8489 section 14.2.", nameof(endpoint)),
    };

    var address = endpoint.Address.GetAddressBytes();
    var bytes = new byte[4 + address.Length];
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0), family);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(endpoint.Port ^ (StunMessage.MagicCookie >> 16)));
    Xor(address, transactionId, family);
    address.CopyTo(bytes, 4);
    return new StunAttribute(type, bytes.Length, bytes);
  }

  internal static StunAttribute CreateXorMappedAddress(IPEndPoint endpoint, ReadOnlySpan<byte> transactionId)
  {
    return CreateXorAddress(StunAttributeType.XorMappedAddress, endpoint, transactionId);
  }

  internal static bool TryDecode(StunAttribute attribute, ReadOnlySpan<byte> transactionId, bool xor, out IPEndPoint? endpoint)
  {
    endpoint = null;
    var value = attribute.PaddedValue.Span[..attribute.Length];
    if (value.Length is not (8 or 20))
    {
      return false;
    }

    var family = BinaryPrimitives.ReadUInt16BigEndian(value[..2]);
    if (family != (value.Length == 8 ? FamilyIpv4 : FamilyIpv6))
    {
      return false;
    }

    var address = value[4..].ToArray();
    var port = BinaryPrimitives.ReadUInt16BigEndian(value[2..]);
    if (xor)
    {
      if (transactionId.Length != StunMessage.TransactionIdLength)
      {
        return false;
      }

      port = (ushort)(port ^ (StunMessage.MagicCookie >> 16));
      Xor(address, transactionId, family);
    }

    endpoint = new IPEndPoint(new IPAddress(address), port);
    return true;
  }

  // Layout per RFC 8489 section 14.2: family, port, then address, with the pion decoder
  // (refs/pion-stun/xoraddr.go) as cross-check.
  private static void Xor(Span<byte> address, ReadOnlySpan<byte> transactionId, ushort family)
  {
    Span<byte> key = stackalloc byte[20];
    BinaryPrimitives.WriteUInt32BigEndian(key, StunMessage.MagicCookie);
    if (family == FamilyIpv6)
    {
      transactionId.CopyTo(key[4..]);
    }

    var keyLength = family == FamilyIpv4 ? 4 : 20;
    for (var i = 0; i < address.Length; i++)
    {
      address[i] ^= key[i % keyLength];
    }
  }
}
