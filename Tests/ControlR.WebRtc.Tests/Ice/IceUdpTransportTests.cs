using System.Net;
using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

public class IceUdpTransportTests
{
  [Fact]
  public async Task DisposeAsync_WhenCalledTwice_DoesNotThrow()
  {
    var transport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    transport.Start();

    await transport.DisposeAsync();
    await transport.DisposeAsync();
  }
}
