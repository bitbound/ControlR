namespace ControlR.WebRtc.Dtls;

internal enum DtlsAlertDescription : byte
{
  CloseNotify = 0,
  UnexpectedMessage = 10,
  HandshakeFailure = 40,
  BadCertificate = 42,
  UnsupportedCertificate = 43,
  IllegalParameter = 47,
  DecodeError = 50,
  DecryptError = 51,
  ProtocolVersion = 70,
  InternalError = 80,
  NoRenegotiation = 100,
}
