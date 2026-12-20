using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace ControlR.WebRtc.Dtls;

// The DTLS ClientHello of RFC 6347 section 4.2.1, which adds the cookie to the TLS 1.2 message.
internal sealed class DtlsClientHello
{
  public const int RandomLength = 32;

  private DtlsClientHello()
  {
  }

  public required IReadOnlyList<ushort> CipherSuites { get; init; }
  public required byte[] CompressionMethods { get; init; }
  public required byte[] Cookie { get; init; }
  public required IReadOnlyList<DtlsExtension> Extensions { get; init; }
  public required byte[] Random { get; init; }
  public required byte[] SessionId { get; init; }
  public required ushort Version { get; init; }

  public static DtlsClientHello Create(byte[] random)
  {
    return new DtlsClientHello
    {
      Version = DtlsVersion.Dtls12,
      Random = random,
      SessionId = [],
      Cookie = [],
      CipherSuites = [(ushort)DtlsCipherSuite.TlsEcdheEcdsaWithAes128GcmSha256],
      CompressionMethods = [0],
      Extensions = DtlsHelloExtensions.ClientHello(),
    };
  }

  public static bool TryParse(ReadOnlySpan<byte> body, [NotNullWhen(true)] out DtlsClientHello? hello)
  {
    hello = null;
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadUInt16(out var version)
        || !reader.TryRead(RandomLength, out var random)
        || !reader.TryReadVector8(out var sessionId)
        || !reader.TryReadVector8(out var cookie)
        || !reader.TryReadVector16(out var suites))
    {
      return false;
    }

    if (suites.Length < 2 || suites.Length % 2 != 0 || !reader.TryReadVector8(out var compression) || compression.IsEmpty)
    {
      return false;
    }

    var cipherSuites = new ushort[suites.Length / 2];
    for (var i = 0; i < cipherSuites.Length; i++)
    {
      cipherSuites[i] = BinaryPrimitives.ReadUInt16BigEndian(suites[(i * 2)..]);
    }

    var extensions = DtlsHelloExtensions.Parse(ref reader);
    if (extensions is null || !reader.IsEmpty || DtlsHelloExtensions.ContainsDuplicate(extensions))
    {
      return false;
    }

    hello = new DtlsClientHello
    {
      Version = version,
      Random = random.ToArray(),
      SessionId = sessionId.ToArray(),
      Cookie = cookie.ToArray(),
      CipherSuites = cipherSuites,
      CompressionMethods = compression.ToArray(),
      Extensions = extensions,
    };
    return true;
  }

  public byte[] Encode()
  {
    var extensionLength = 2;
    foreach (var extension in Extensions)
    {
      extensionLength += 4 + extension.Data.Length;
    }

    var writer = new DtlsByteWriter(new byte[RandomLength + SessionId.Length + Cookie.Length + (CipherSuites.Count * 2) + CompressionMethods.Length + extensionLength + 16]);
    writer.WriteUInt16(Version);
    writer.Write(Random);
    writer.WriteVector8(SessionId);
    writer.WriteVector8(Cookie);
    writer.WriteUInt16((ushort)(CipherSuites.Count * 2));
    foreach (var suite in CipherSuites)
    {
      writer.WriteUInt16(suite);
    }

    writer.WriteVector8(CompressionMethods);
    DtlsHelloExtensions.Write(ref writer, Extensions);
    return writer.Written.ToArray();
  }

  // RFC 6347 section 4.2.1 has the ClientHello sent in answer to a HelloVerifyRequest repeat every other parameter of the first one.
  public DtlsClientHello WithCookie(byte[] cookie)
  {
    return new DtlsClientHello
    {
      Version = Version,
      Random = Random,
      SessionId = SessionId,
      Cookie = cookie,
      CipherSuites = CipherSuites,
      CompressionMethods = CompressionMethods,
      Extensions = Extensions,
    };
  }

  public DtlsClientHello WithSessionId(byte[] sessionId)
  {
    return new DtlsClientHello
    {
      Version = Version,
      Random = Random,
      SessionId = sessionId,
      Cookie = Cookie,
      CipherSuites = CipherSuites,
      CompressionMethods = CompressionMethods,
      Extensions = Extensions,
    };
  }
}
