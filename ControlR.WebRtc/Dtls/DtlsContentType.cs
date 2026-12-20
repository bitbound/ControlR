namespace ControlR.WebRtc.Dtls;

internal enum DtlsContentType : byte
{
  ChangeCipherSpec = 20,
  Alert = 21,
  Handshake = 22,
  ApplicationData = 23,
}
