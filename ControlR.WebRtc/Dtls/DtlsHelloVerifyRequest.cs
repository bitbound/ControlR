using System.Diagnostics.CodeAnalysis;

namespace ControlR.WebRtc.Dtls;

// The DTLS-only HelloVerifyRequest of RFC 6347 section 4.2.1.
internal static class DtlsHelloVerifyRequest
{
  public static byte[] Encode(ReadOnlySpan<byte> cookie)
  {
    var writer = new DtlsByteWriter(new byte[3 + cookie.Length]);
    writer.WriteUInt16(DtlsVersion.Dtls10);
    writer.WriteVector8(cookie);
    return writer.Written.ToArray();
  }

  public static bool TryParse(ReadOnlySpan<byte> body, [NotNullWhen(true)] out byte[]? cookie)
  {
    cookie = null;
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadUInt16(out _) || !reader.TryReadVector8(out var parsed) || !reader.IsEmpty)
    {
      return false;
    }

    cookie = parsed.ToArray();
    return true;
  }
}
