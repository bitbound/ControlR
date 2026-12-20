namespace ControlR.WebRtc.Dtls;

internal static class DtlsVersion
{

  // RFC 6347 section 4.2.1 has a DTLS 1.2 server label the HelloVerifyRequest with version 1.0,
  // because that version only indicates packet formatting.
  public const ushort Dtls10 = 0xFEFF;
  public const ushort Dtls12 = (Major << 8) | Minor;

  // RFC 6347 section 4.1 identifies DTLS 1.2 on the wire as version { 254, 253 }.
  public const byte Major = 254;
  public const byte Minor = 253;
}
