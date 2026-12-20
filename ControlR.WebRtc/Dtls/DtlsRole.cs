namespace ControlR.WebRtc.Dtls;

// Which side of the DTLS handshake this transport runs. RFC 9429 section 5.3.1 has the answerer
// take the active setup role, and this stack runs that side as the DTLS client.
public enum DtlsRole
{
  Client,
  Server,
}
