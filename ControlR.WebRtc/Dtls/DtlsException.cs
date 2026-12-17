namespace ControlR.WebRtc.Dtls;

// A DTLS handshake that failed or never completed.
public sealed class DtlsException : Exception
{
  public DtlsException(string message)
      : base(message)
  {
  }

  public DtlsException(string message, Exception innerException)
      : base(message, innerException)
  {
  }
}
