using System.Collections.Concurrent;
using System.Net;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Tests.Ice;

namespace ControlR.WebRtc.Tests.Dtls;

// The handshake over real sockets: first across two host transports, then across the pair two
// full ICE agents selected.
public class RTCDtlsTransportIntegrationTests
{
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_OverThePairTwoIceAgentsSelected_CompletesAndCarriesData()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);
    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);
    await IceAgentDiagnostics.WaitForConclusionAsync(offerer, answerer, cancellation.Token);
    using var clientCertificate = RTCCertificate.GenerateCertificate();
    using var serverCertificate = RTCCertificate.GenerateCertificate();
    await using var client = new RTCDtlsTransport(
        DtlsRole.Client,
        clientCertificate,
        serverCertificate.Fingerprint,
        offerer.OpenSelectedPair() ?? throw new InvalidOperationException("The offerer selected no pair."));
    await using var server = new RTCDtlsTransport(
        DtlsRole.Server,
        serverCertificate,
        clientCertificate.Fingerprint,
        answerer.OpenSelectedPair() ?? throw new InvalidOperationException("The answerer selected no pair."));
    var clientReceived = new ConcurrentQueue<byte[]>();
    var serverReceived = new ConcurrentQueue<byte[]>();
    client.DatagramReceived += datagram => clientReceived.Enqueue(datagram.ToArray());
    server.DatagramReceived += datagram => serverReceived.Enqueue(datagram.ToArray());

    await Task.WhenAll(
        client.ConnectAsync(TestContext.Current.CancellationToken),
        server.ConnectAsync(TestContext.Current.CancellationToken));
    client.Send([2, 7, 1]);
    server.Send([1, 8, 2, 8]);

    await WaitUntilAsync(() => clientReceived.Count == 1 && serverReceived.Count == 1, _wait);
    Assert.Equal(new byte[] { 2, 7, 1 }, serverReceived.Single());
    Assert.Equal(new byte[] { 1, 8, 2, 8 }, clientReceived.Single());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task ConnectAsync_OverTwoIceUdpTransports_CompletesAndCarriesData()
  {
    await using var clientSocket = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    await using var serverSocket = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    clientSocket.Start();
    serverSocket.Start();
    using var clientCertificate = RTCCertificate.GenerateCertificate();
    using var serverCertificate = RTCCertificate.GenerateCertificate();
    await using var client = new RTCDtlsTransport(
        DtlsRole.Client,
        clientCertificate,
        serverCertificate.Fingerprint,
        new IcePairDatagramTransport(clientSocket, serverSocket.LocalEndPoint));
    await using var server = new RTCDtlsTransport(
        DtlsRole.Server,
        serverCertificate,
        clientCertificate.Fingerprint,
        new IcePairDatagramTransport(serverSocket, clientSocket.LocalEndPoint));
    var received = new ConcurrentQueue<byte[]>();
    server.DatagramReceived += datagram => received.Enqueue(datagram.ToArray());

    await Task.WhenAll(
        client.ConnectAsync(TestContext.Current.CancellationToken),
        server.ConnectAsync(TestContext.Current.CancellationToken));
    client.Send([8, 8]);

    await WaitUntilAsync(() => received.Count == 1, _wait);
    Assert.Equal(new byte[] { 8, 8 }, received.Single());
    Assert.Equal(RTCDtlsTransportState.Connected, server.State);
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
  {
    var deadline = DateTimeOffset.UtcNow + timeout;
    while (!condition() && DateTimeOffset.UtcNow < deadline)
    {
      await Task.Delay(20, TestContext.Current.CancellationToken);
    }

    Assert.True(condition(), "The condition was not met before the timeout.");
  }
}
