namespace ControlR.WebRtc.Stun;

// Attribute numbers from RFC 8489 sections 18.3.1 and 18.3.2, plus the four ICE attributes
// from RFC 8445 section 20.1. ICE-CONTROLLED is 0x8029 and ICE-CONTROLLING is 0x802A.
public static class StunAttributeType
{
  public const ushort ErrorCode = 0x0009;
  public const ushort Fingerprint = 0x8028;
  public const ushort IceControlled = 0x8029;
  public const ushort IceControlling = 0x802A;
  public const ushort MappedAddress = 0x0001;
  public const ushort MessageIntegrity = 0x0008;
  public const ushort MessageIntegritySha256 = 0x001C;
  public const ushort Nonce = 0x0015;
  public const ushort Priority = 0x0024;
  public const ushort Realm = 0x0014;
  public const ushort Software = 0x8022;
  public const ushort UnknownAttributes = 0x000A;
  public const ushort UseCandidate = 0x0025;
  public const ushort Userhash = 0x001E;
  public const ushort Username = 0x0006;
  public const ushort XorMappedAddress = 0x0020;

  internal static bool IsComprehensionRequired(ushort type)
  {
    return type < 0x8000;
  }
}
