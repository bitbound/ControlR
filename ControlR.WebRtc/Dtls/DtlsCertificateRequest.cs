namespace ControlR.WebRtc.Dtls;

// The CertificateRequest of RFC 5246 section 7.4.4. The server lists no certificate authorities
// because a WebRTC certificate is self-signed and is trusted through its SDP fingerprint.
internal static class DtlsCertificateRequest
{
  private static readonly DtlsSignatureScheme[] _schemes = [DtlsSignatureScheme.EcdsaSecp256r1Sha256];

  // True only when the request admits a certificate the stack can send, an ECDSA key signed
  // with sha256. RFC 5246 section 7.4.4 requires the client to honor both lists.
  public static bool AcceptsEcdsaSha256(ReadOnlySpan<byte> body)
  {
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadVector8(out var certificateTypes) || !reader.TryReadVector16(out var schemes) || !reader.TryReadVector16(out _))
    {
      return false;
    }

    if (!reader.IsEmpty || certificateTypes.IndexOf(DtlsEc.EcdsaSignCertificateType) < 0 || schemes.Length % 2 != 0)
    {
      return false;
    }

    for (var i = 0; i < schemes.Length; i += 2)
    {
      if (schemes[i] == DtlsSignatureScheme.EcdsaSecp256r1Sha256.Hash && schemes[i + 1] == DtlsSignatureScheme.EcdsaSecp256r1Sha256.Signature)
      {
        return true;
      }
    }

    return false;
  }

  public static byte[] Encode()
  {
    var writer = new DtlsByteWriter(new byte[16]);
    writer.WriteVector8([DtlsEc.EcdsaSignCertificateType]);
    writer.WriteUInt16((ushort)(_schemes.Length * 2));
    foreach (var scheme in _schemes)
    {
      scheme.WriteTo(ref writer);
    }

    writer.WriteVector16([]);
    return writer.Written.ToArray();
  }
}
