namespace ControlR.WebRtc.Sctp;

// An SCTP association that failed or never completed.
public sealed class SctpException : Exception
{
  public SctpException(string message)
      : base(message)
  {
  }

  public SctpException(string message, Exception innerException)
      : base(message, innerException)
  {
  }
}
