namespace ControlR.WebRtc.Dtls;

// The CertificateVerify of RFC 5246 section 7.4.8, a digitally-signed struct.
internal static class DtlsCertificateVerify
{
  public static byte[] Encode(DtlsSignatureScheme scheme, ReadOnlySpan<byte> signature)
  {
    var writer = new DtlsByteWriter(new byte[signature.Length + 4]);
    scheme.WriteTo(ref writer);
    writer.WriteVector16(signature);
    return writer.Written.ToArray();
  }

  public static bool TryParse(ReadOnlySpan<byte> body, out DtlsSignatureScheme scheme, out ReadOnlySpan<byte> signature)
  {
    scheme = default;
    signature = [];
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadByte(out var hash) || !reader.TryReadByte(out var signatureAlgorithm) || !reader.TryReadVector16(out var signed) || !reader.IsEmpty || signed.IsEmpty)
    {
      return false;
    }

    scheme = new DtlsSignatureScheme(hash, signatureAlgorithm);
    signature = signed;
    return true;
  }
}
