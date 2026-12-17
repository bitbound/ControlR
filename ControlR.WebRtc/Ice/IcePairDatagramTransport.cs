using System.Net;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Ice;

// Confines a host socket to the remote endpoint of one candidate pair, which is the datagram
// channel a DTLS transport runs over.
internal sealed class IcePairDatagramTransport : IDtlsDatagramTransport
{
  private readonly IPEndPoint _remote;
  private readonly IceUdpTransport _transport;

  public IcePairDatagramTransport(IceUdpTransport transport, IPEndPoint remote)
  {
    _transport = transport;
    _remote = remote;
    _transport.DtlsDatagramReceived += OnDtlsDatagramReceived;
  }

  public event Action<ReadOnlyMemory<byte>>? DatagramReceived;

  public void Dispose()
  {
    _transport.DtlsDatagramReceived -= OnDtlsDatagramReceived;
  }

  public void Send(ReadOnlySpan<byte> datagram)
  {
    _transport.Send(datagram, _remote);
  }

  private void OnDtlsDatagramReceived(ReadOnlyMemory<byte> datagram, IPEndPoint sender)
  {
    if (sender.Equals(_remote))
    {
      DatagramReceived?.Invoke(datagram);
    }
  }
}
