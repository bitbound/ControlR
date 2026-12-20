namespace ControlR.WebRtc.Stun;

// Attribute numbers from RFC 8489 sections 18.3.1 and 18.3.2, the four ICE attributes from
// RFC 8445 section 20.1 (ICE-CONTROLLED is 0x8029 and ICE-CONTROLLING is 0x802A), and the TURN
// attributes of RFC 8656 section 18 that this stack sends or reads.
public static class StunAttributeType
{
  public const ushort ChannelNumber = 0x000C;
  public const ushort Data = 0x0013;
  public const ushort ErrorCode = 0x0009;
  public const ushort Fingerprint = 0x8028;
  public const ushort IceControlled = 0x8029;
  public const ushort IceControlling = 0x802A;
  public const ushort Lifetime = 0x000D;
  public const ushort MappedAddress = 0x0001;
  public const ushort MessageIntegrity = 0x0008;
  public const ushort MessageIntegritySha256 = 0x001C;
  public const ushort Nonce = 0x0015;
  public const ushort Priority = 0x0024;
  public const ushort Realm = 0x0014;
  public const ushort RequestedTransport = 0x0019;
  public const ushort Software = 0x8022;
  public const ushort UnknownAttributes = 0x000A;
  public const ushort UseCandidate = 0x0025;
  public const ushort Userhash = 0x001E;
  public const ushort Username = 0x0006;
  public const ushort XorMappedAddress = 0x0020;
  public const ushort XorPeerAddress = 0x0012;
  public const ushort XorRelayedAddress = 0x0016;

  internal static bool IsComprehensionRequired(ushort type)
  {
    return type < 0x8000;
  }

  // RFC 8656 sections 18.3 and 18.5 encode XOR-PEER-ADDRESS and XOR-RELAYED-ADDRESS the way
  // RFC 8489 section 14.2 encodes XOR-MAPPED-ADDRESS.
  internal static bool IsXorEncoded(ushort type)
  {
    return type is XorMappedAddress or XorPeerAddress or XorRelayedAddress;
  }
}
