namespace ControlR.WebRtc.Dtls;

// A handshake failure and the fatal alert RFC 5246 section 7.2 sends for it.
internal sealed class DtlsHandshakeException : Exception
{
  public DtlsHandshakeException(DtlsAlert alert, string message)
      : base(message)
  {
    Alert = alert;
  }

  public DtlsAlert Alert { get; }
}
