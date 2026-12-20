namespace ControlR.WebRtc.Dtls;

// The ECDHE ClientKeyExchange of RFC 4492 section 5.7, which carries the client's point.
internal static class DtlsClientKeyExchange
{
  public static byte[] Encode(ReadOnlySpan<byte> publicPoint)
  {
    var writer = new DtlsByteWriter(new byte[publicPoint.Length + 1]);
    writer.WriteVector8(publicPoint);
    return writer.Written.ToArray();
  }

  public static bool TryParse(ReadOnlySpan<byte> body, out ReadOnlySpan<byte> publicPoint)
  {
    publicPoint = [];
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadVector8(out var point) || !reader.IsEmpty || point.IsEmpty)
    {
      return false;
    }

    publicPoint = point;
    return true;
  }
}
