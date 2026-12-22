using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Sctp;

// Adapts an established DTLS transport to the datagram channel an association runs over. The DTLS
// transport stays owned by the caller, so disposing the adapter only stops the subscription.
internal sealed class DtlsDatagramTransport : IDtlsDatagramTransport
{
  private readonly RTCDtlsTransport _transport;

  public DtlsDatagramTransport(RTCDtlsTransport transport)
  {
    ArgumentNullException.ThrowIfNull(transport);
    _transport = transport;
    _transport.DatagramReceived += OnDatagramReceived;
  }

  public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

  public void Dispose()
  {
    _transport.DatagramReceived -= OnDatagramReceived;
  }

  public void Send(ReadOnlySpan<byte> datagram)
  {
    _transport.Send(datagram);
  }

  private void OnDatagramReceived(ReadOnlyMemory<byte> datagram)
  {
    DatagramReceived?.Invoke(datagram);
  }
}
