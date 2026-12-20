using System.Diagnostics.CodeAnalysis;

namespace ControlR.WebRtc.Dtls;

// The Certificate message of RFC 5246 section 7.4.2, a list of DER-encoded certificates.
internal static class DtlsCertificateMessage
{
  public static byte[] Encode(ReadOnlySpan<byte> certificate)
  {
    var writer = new DtlsByteWriter(new byte[6 + certificate.Length]);
    writer.WriteUInt24(3 + certificate.Length);
    writer.WriteUInt24(certificate.Length);
    writer.Write(certificate);
    return writer.Written.ToArray();
  }

  public static bool TryParse(ReadOnlySpan<byte> body, [NotNullWhen(true)] out IReadOnlyList<ReadOnlyMemory<byte>>? certificates)
  {
    certificates = null;
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadVector24(out var list) || !reader.IsEmpty)
    {
      return false;
    }

    var parsed = new List<ReadOnlyMemory<byte>>();
    var listReader = new DtlsByteReader(list);
    while (!listReader.IsEmpty)
    {
      if (!listReader.TryReadVector24(out var certificate))
      {
        return false;
      }

      // RFC 5246 section 4.7 bounds each ASN.1Cert at 1..2^24-1 bytes, so an empty entry is malformed.
      if (certificate.IsEmpty)
      {
        return false;
      }

      parsed.Add(certificate.ToArray());
    }

    certificates = parsed;
    return true;
  }
}
