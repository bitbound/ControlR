namespace ControlR.WebRtc.Dtls;

// RFC 5246 section 7.4 fixes the wire values. They are not contiguous.
internal enum DtlsHandshakeType : byte
{
  HelloRequest = 0,
  ClientHello = 1,
  ServerHello = 2,

  // RFC 6347 section 4.2.1 adds this one to the TLS values.
  HelloVerifyRequest = 3,

  Certificate = 11,
  ServerKeyExchange = 12,
  CertificateRequest = 13,
  ServerHelloDone = 14,
  CertificateVerify = 15,
  ClientKeyExchange = 16,
  Finished = 20,
}
