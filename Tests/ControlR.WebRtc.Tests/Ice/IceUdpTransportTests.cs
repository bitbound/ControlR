using System.Net;
using System.Net.Sockets;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Ice;

public class IceUdpTransportTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DisposeAsync_WhenCalledTwice_DoesNotThrow()
  {
    var transport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    transport.Start();

    await transport.DisposeAsync();
    await transport.DisposeAsync();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RequestReceived_WhenTheSubscriberThrows_TheSocketStillAnswersTheNextRequest()
  {
    var transport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    var dispatches = 0;
    transport.RequestVerificationPassword = "probe-secret";
    transport.RequestReceived += (_, _) =>
    {
      Interlocked.Increment(ref dispatches);
      throw new InvalidOperationException("A faulty subscriber.");
    };
    transport.Start();

    var request = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [
          StunAttribute.Create(StunAttributeType.Username, "probeufrag:peer"),
          StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
        ]);
    var datagram = request.WriteSigned("probe-secret", StunIntegrityAlgorithm.Sha1);
    using var probe = new UdpClient(AddressFamily.InterNetwork);

    await probe.SendAsync(datagram, transport.LocalEndPoint, TestContext.Current.CancellationToken);
    await WaitForDispatchesAsync(() => Volatile.Read(ref dispatches) >= 1);

    await probe.SendAsync(datagram, transport.LocalEndPoint, TestContext.Current.CancellationToken);
    await WaitForDispatchesAsync(() => Volatile.Read(ref dispatches) >= 2);
    Assert.Equal(2, Volatile.Read(ref dispatches));

    await transport.DisposeAsync();
  }

  private static async Task WaitForDispatchesAsync(Func<bool> condition)
  {
    for (var attempt = 0; attempt < 500 && !condition(); attempt++)
    {
      await Task.Delay(20);
    }
  }
}
