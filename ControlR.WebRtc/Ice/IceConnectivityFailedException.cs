namespace ControlR.WebRtc.Ice;

// Signals that the ICE checklist failed with every candidate pair terminal and no valid pair
// for a component. RFC 8445 section 6.1.2.1.
public sealed class IceConnectivityFailedException : Exception
{
  public IceConnectivityFailedException()
      : base("ICE connectivity checks failed without a nominated pair. RFC 8445 section 6.1.2.1.")
  {
  }
}
