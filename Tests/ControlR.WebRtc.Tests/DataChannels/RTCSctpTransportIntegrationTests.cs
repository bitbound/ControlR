using System.Collections.Concurrent;
using ControlR.WebRtc.DataChannels;
using ControlR.WebRtc.Dtls;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Tests.Ice;

namespace ControlR.WebRtc.Tests.DataChannels;

// The whole stack over real sockets: ICE selects a pair, DTLS runs over it, and SCTP opens a data
// channel with DCEP on top of it.
public class RTCSctpTransportIntegrationTests
{
  private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task CreateDataChannel_OverThePairTwoIceAgentsSelected_OpensAChannelAndCarriesMessages()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);
    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);
    await IceAgentDiagnostics.WaitForConclusionAsync(offerer, answerer, cancellation.Token);
    using var clientCertificate = RTCCertificate.GenerateCertificate();
    using var serverCertificate = RTCCertificate.GenerateCertificate();
    await using var clientDtls = new RTCDtlsTransport(
        DtlsRole.Client,
        clientCertificate,
        serverCertificate.Fingerprint,
        offerer.OpenSelectedPair() ?? throw new InvalidOperationException("The offerer selected no pair."));
    await using var serverDtls = new RTCDtlsTransport(
        DtlsRole.Server,
        serverCertificate,
        clientCertificate.Fingerprint,
        answerer.OpenSelectedPair() ?? throw new InvalidOperationException("The answerer selected no pair."));
    await Task.WhenAll(clientDtls.ConnectAsync(cancellation.Token), serverDtls.ConnectAsync(cancellation.Token));
    await using var client = new RTCSctpTransport(DtlsRole.Client, clientDtls);
    await using var server = new RTCSctpTransport(DtlsRole.Server, serverDtls);
    await Task.WhenAll(client.ConnectAsync(cancellation.Token), server.ConnectAsync(cancellation.Token));

    var received = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
    server.DataChannelReceived += channel => received.TrySetResult(channel);
    var clientChannel = client.CreateDataChannel("integration");
    var serverChannel = await received.Task.WaitAsync(_wait, cancellation.Token);
    await WaitUntilAsync(() => clientChannel.ReadyState == RTCDataChannelState.Open, _wait, cancellation.Token);
    var serverMessages = new ConcurrentQueue<RTCDataChannelMessage>();
    serverChannel.MessageReceived += message => serverMessages.Enqueue(message);
    var clientMessages = new ConcurrentQueue<RTCDataChannelMessage>();
    clientChannel.MessageReceived += message => clientMessages.Enqueue(message);

    clientChannel.Send("over the wire");
    clientChannel.Send(new byte[] { 1, 2, 3 });
    serverChannel.Send(new byte[] { 4, 5 });

    await WaitUntilAsync(() => serverMessages.Count == 2 && clientMessages.Count == 1, _wait, cancellation.Token);
    Assert.Equal("over the wire", serverMessages.First().GetText());
    Assert.Equal(new byte[] { 1, 2, 3 }, serverMessages.Last().Data.ToArray());
    Assert.Equal(new byte[] { 4, 5 }, clientMessages.Single().Data.ToArray());

    // RFC 8832 section 6 has the DTLS client open even stream identifiers.
    Assert.Equal(0, clientChannel.Id);
    Assert.Equal(clientChannel.Id, serverChannel.Id);
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken cancellationToken)
  {
    var deadline = DateTimeOffset.UtcNow + timeout;
    while (!condition() && DateTimeOffset.UtcNow < deadline)
    {
      await Task.Delay(20, cancellationToken);
    }

    Assert.True(condition(), "The condition was not met before the timeout.");
  }
}
