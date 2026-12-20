using System.Security.Cryptography;

namespace ControlR.WebRtc.Dtls;

// The ephemeral P-256 key agreement of RFC 4492 section 5.4.
internal sealed class DtlsEcdhKeyPair : IDisposable
{
  private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

  // RFC 4492 section 5.10 makes the premaster secret the x coordinate of the shared point at the full field size, as a raw P-256 agreement returns.
  public byte[] DeriveSharedSecret(ReadOnlySpan<byte> peerPoint)
  {
    using var peer = ImportPublicPoint(peerPoint);

    // PublicKey builds a fresh disposable wrapper on every access, so it gets its own using.
    using var publicKey = peer.PublicKey;
    return _key.DeriveRawSecretAgreement(publicKey);
  }

  public void Dispose()
  {
    _key.Dispose();
  }

  // The uncompressed point encoding of ANSI X9.62 section 4.3.6 that RFC 4492 section 5.4 sends.
  public byte[] ExportPublicPoint()
  {
    var point = _key.ExportParameters(false).Q;
    var encoded = new byte[DtlsEc.PointLength];
    encoded[0] = DtlsEc.UncompressedFormat;
    PadCoordinate(point.X, encoded.AsSpan(1, DtlsEc.CoordinateLength));
    PadCoordinate(point.Y, encoded.AsSpan(1 + DtlsEc.CoordinateLength, DtlsEc.CoordinateLength));
    return encoded;
  }

  private static ECDiffieHellman ImportPublicPoint(ReadOnlySpan<byte> point)
  {
    if (point.Length != DtlsEc.PointLength || point[0] != DtlsEc.UncompressedFormat)
    {
      throw new FormatException("An ECDHE point must be an uncompressed P-256 point.");
    }

    return ECDiffieHellman.Create(new ECParameters
    {
      Curve = ECCurve.NamedCurves.nistP256,
      Q = new ECPoint
      {
        X = point[1..(1 + DtlsEc.CoordinateLength)].ToArray(),
        Y = point[(1 + DtlsEc.CoordinateLength)..].ToArray(),
      },
    });
  }

  private static void PadCoordinate(byte[]? coordinate, Span<byte> destination)
  {
    destination.Clear();
    var source = coordinate ?? throw new FormatException("An ECDHE point is missing a coordinate.");
    source.AsSpan(Math.Max(0, source.Length - destination.Length)).CopyTo(destination[^Math.Min(source.Length, destination.Length)..]);
  }
}
