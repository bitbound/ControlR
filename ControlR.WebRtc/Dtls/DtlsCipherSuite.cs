namespace ControlR.WebRtc.Dtls;

internal enum DtlsCipherSuite : ushort
{
  // RFC 8827 section 6.5 requires every implementation to support this suite with P-256.
  TlsEcdheEcdsaWithAes128GcmSha256 = 0xC02B,
}
