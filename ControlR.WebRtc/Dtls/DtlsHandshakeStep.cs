namespace ControlR.WebRtc.Dtls;

// What one inbound handshake fragment made the state machine do.
internal sealed class DtlsHandshakeStep
{
  public static readonly DtlsHandshakeStep None = new();

  public DtlsHandshakeStep(DtlsFlight? flight = null, bool resendLastFlight = false, bool isComplete = false, DtlsAlert? alert = null)
  {
    Flight = flight;
    ResendLastFlight = resendLastFlight;
    IsComplete = isComplete;
    Alert = alert;
  }

  private DtlsHandshakeStep()
  {
  }

  // A warning alert to send without failing the handshake, such as no_renegotiation.
  public DtlsAlert? Alert { get; }

  // A new flight to send.
  public DtlsFlight? Flight { get; }

  // The handshake finished on this side.
  public bool IsComplete { get; }

  // The peer retransmitted, so the last flight goes out again.
  public bool ResendLastFlight { get; }
}
