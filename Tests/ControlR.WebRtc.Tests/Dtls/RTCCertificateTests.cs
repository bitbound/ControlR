using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class RTCCertificateTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Expires_IsThirtyDaysAfterGeneration()
  {
    using var certificate = RTCCertificate.GenerateCertificate();
    var generated = DateTimeOffset.UtcNow;

    Assert.InRange(certificate.Expires - generated, TimeSpan.FromDays(30) - TimeSpan.FromSeconds(5), TimeSpan.FromDays(30));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void GenerateCertificate_CreatesASelfSignedP256CertificateWhoseFingerprintIsTheSha256OfItsDer()
  {
    using var certificate = RTCCertificate.GenerateCertificate();
    using var publicKey = certificate.Certificate.GetECDsaPublicKey();

    // RFC 8827 section 6.5 requires the P-256 curve, and RFC 8122 section 5 fingerprints the DER.
    Assert.NotNull(publicKey);
    Assert.Equal(256, publicKey.KeySize);
    Assert.Equal(certificate.Certificate.Subject, certificate.Certificate.Issuer);
    Assert.Equal(
        certificate.Key.ExportSubjectPublicKeyInfo(),
        certificate.Certificate.PublicKey.ExportSubjectPublicKeyInfo());
    Assert.Equal("sha-256", certificate.Fingerprint.Algorithm);
    Assert.Equal(SHA256.HashData(certificate.Certificate.RawData), certificate.Fingerprint.Digest);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void GenerateCertificate_EveryCallMakesANewKeyPair()
  {
    // RFC 8827 section 6.5 asks for a new authentication key pair for every new call.
    using var first = RTCCertificate.GenerateCertificate();
    using var second = RTCCertificate.GenerateCertificate();

    Assert.NotEqual(first.Fingerprint, second.Fingerprint);
  }
}
