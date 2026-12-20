using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Dtls;

// The self-signed ECDSA P-256 certificate of a WebRTC endpoint, which RFC 8827 section 6.5
// requires. Its SHA-256 fingerprint is what the SDP a=fingerprint attribute publishes.
public sealed class RTCCertificate : IDisposable
{
  private const string Sha256 = "sha-256";
  private const string SubjectName = "CN=ControlR";

  // RFC 8827 section 6.5 has the API generate a new key pair for every new call, so a
  // certificate only needs to outlive the connection that uses it.
  private static readonly TimeSpan _lifetime = TimeSpan.FromDays(30);

  private readonly X509Certificate2 _certificate;
  private readonly ECDsa _key;
  private int _disposed;

  private RTCCertificate(ECDsa key, X509Certificate2 certificate, DateTimeOffset expires)
  {
    _key = key;
    _certificate = certificate;
    Expires = expires;
    Fingerprint = new SdpFingerprint(Sha256, SHA256.HashData(certificate.RawData));
  }

  public DateTimeOffset Expires { get; }

  // The W3C spec returns a sequence of fingerprints because a certificate may support several
  // algorithms. This stack signs with ECDSA P-256 only, so there is exactly one.
  public SdpFingerprint Fingerprint { get; }

  internal X509Certificate2 Certificate => _certificate;
  internal ECDsa Key => _key;

  public static RTCCertificate GenerateCertificate()
  {
    var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    try
    {
      var request = new CertificateRequest(SubjectName, key, HashAlgorithmName.SHA256);
      var notBefore = DateTimeOffset.UtcNow;
      var certificate = request.CreateSelfSigned(notBefore, notBefore.Add(_lifetime));
      return new RTCCertificate(key, certificate, notBefore.Add(_lifetime));
    }
    catch
    {
      key.Dispose();
      throw;
    }
  }

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    _certificate.Dispose();
    _key.Dispose();
  }
}
