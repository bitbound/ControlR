namespace ControlR.WebRtc.Dtls;

internal static class DtlsEc
{

  // ANSI X9.62 section 4.3.6 uncompressed point: one format byte then two 32-byte coordinates.
  public const int CoordinateLength = 32;

  // RFC 4492 section 5.5 names this certificate type ecdsa_sign.
  public const byte EcdsaSignCertificateType = 64;

  // RFC 4492 section 5.1.1 names this curve secp256r1, which RFC 8827 section 6.5 requires.
  public const byte NamedCurveType = 3;
  public const int PointLength = 1 + (2 * CoordinateLength);
  public const ushort Secp256r1 = 23;
  public const byte UncompressedFormat = 4;
}
