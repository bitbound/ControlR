namespace ControlR.WebRtc.Dtls;

// The ECDHE ServerKeyExchange of RFC 4492 section 5.4. SignedParameters covers the curve
// parameters and the point, which is what the server signs.
internal static class DtlsServerKeyExchange
{
  public static byte[] Encode(ReadOnlySpan<byte> publicPoint, ReadOnlySpan<byte> signature)
  {
    var writer = new DtlsByteWriter(new byte[publicPoint.Length + signature.Length + 12]);
    writer.WriteByte(DtlsEc.NamedCurveType);
    writer.WriteUInt16(DtlsEc.Secp256r1);
    writer.WriteVector8(publicPoint);
    DtlsSignatureScheme.EcdsaSecp256r1Sha256.WriteTo(ref writer);
    writer.WriteVector16(signature);
    return writer.Written.ToArray();
  }

  public static bool TryParse(
      ReadOnlySpan<byte> body,
      out ReadOnlySpan<byte> signedParameters,
      out ReadOnlySpan<byte> publicPoint,
      out ReadOnlySpan<byte> signature)
  {
    signedParameters = [];
    publicPoint = [];
    signature = [];
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadByte(out var curveType)
        || !reader.TryReadUInt16(out var namedCurve)
        || !reader.TryReadVector8(out var point)
        || !reader.TryReadByte(out var hash)
        || !reader.TryReadByte(out var signatureAlgorithm)
        || !reader.TryReadVector16(out var signed)
        || !reader.IsEmpty)
    {
      return false;
    }

    if (curveType != DtlsEc.NamedCurveType || namedCurve != DtlsEc.Secp256r1)
    {
      return false;
    }

    if (hash != DtlsSignatureScheme.EcdsaSecp256r1Sha256.Hash || signatureAlgorithm != DtlsSignatureScheme.EcdsaSecp256r1Sha256.Signature)
    {
      return false;
    }

    signedParameters = body[..(point.Length + 4)];
    publicPoint = point;
    signature = signed;
    return true;
  }
}
