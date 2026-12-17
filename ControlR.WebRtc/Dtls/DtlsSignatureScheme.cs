namespace ControlR.WebRtc.Dtls;

// RFC 5246 section 7.4.1.4.1 gives hash sha256(4) and signature ecdsa(3).
internal readonly record struct DtlsSignatureScheme(byte Hash, byte Signature)
{
  public static readonly DtlsSignatureScheme EcdsaSecp256r1Sha256 = new(4, 3);

  public void WriteTo(ref DtlsByteWriter writer)
  {
    writer.WriteByte(Hash);
    writer.WriteByte(Signature);
  }
}
