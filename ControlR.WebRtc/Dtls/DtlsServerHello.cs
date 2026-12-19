using System.Diagnostics.CodeAnalysis;

namespace ControlR.WebRtc.Dtls;

// The ServerHello of RFC 5246 section 7.4.1.3 as DTLS carries it.
internal sealed class DtlsServerHello
{
  public const int RandomLength = 32;

  private DtlsServerHello()
  {
  }

  public required DtlsCipherSuite CipherSuite { get; init; }
  public required byte CompressionMethod { get; init; }
  public required IReadOnlyList<DtlsExtension> Extensions { get; init; }
  public required byte[] Random { get; init; }
  public required ushort Version { get; init; }

  public static DtlsServerHello Create(byte[] random, bool extendedMasterSecret)
  {
    var extensions = new List<DtlsExtension> { new(DtlsExtensionType.RenegotiationInfo, new byte[] { 0 }) };
    if (extendedMasterSecret)
    {
      extensions.Add(new DtlsExtension(DtlsExtensionType.ExtendedMasterSecret, ReadOnlyMemory<byte>.Empty));
    }

    return new DtlsServerHello
    {
      Version = DtlsVersion.Dtls12,
      Random = random,
      CipherSuite = DtlsCipherSuite.TlsEcdheEcdsaWithAes128GcmSha256,
      CompressionMethod = 0,
      Extensions = extensions,
    };
  }

  public static bool TryParse(ReadOnlySpan<byte> body, [NotNullWhen(true)] out DtlsServerHello? hello)
  {
    hello = null;
    var reader = new DtlsByteReader(body);
    if (!reader.TryReadUInt16(out var version)
        || !reader.TryRead(RandomLength, out var random)
        || !reader.TryReadVector8(out _)
        || !reader.TryReadUInt16(out var cipherSuite)
        || !reader.TryReadByte(out var compression))
    {
      return false;
    }

    var extensions = DtlsHelloExtensions.Parse(ref reader);
    if (extensions is null || !reader.IsEmpty || DtlsHelloExtensions.ContainsDuplicate(extensions))
    {
      return false;
    }

    hello = new DtlsServerHello
    {
      Version = version,
      Random = random.ToArray(),
      CipherSuite = (DtlsCipherSuite)cipherSuite,
      CompressionMethod = compression,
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

    var writer = new DtlsByteWriter(new byte[RandomLength + extensionLength + 16]);
    writer.WriteUInt16(Version);
    writer.Write(Random);
    writer.WriteVector8([]);
    writer.WriteUInt16((ushort)CipherSuite);
    writer.WriteByte(CompressionMethod);
    DtlsHelloExtensions.Write(ref writer, Extensions);
    return writer.Written.ToArray();
  }
}
