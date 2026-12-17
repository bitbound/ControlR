namespace ControlR.WebRtc.Dtls;

// A datagram channel to one fixed peer, which an RTCDtlsTransport runs over. Send and
// DatagramReceived may run on any thread.
public interface IDtlsDatagramTransport : IDisposable
{
  event Action<ReadOnlyMemory<byte>>? DatagramReceived;

  void Send(ReadOnlySpan<byte> datagram);
}
