using System.Net;
using System.Net.Sockets;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Ice;

public class IceAgentTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task Constructor_WhenIntervalsSitOnTheFloors_AcceptsThem()
  {
    await using var agent = new IceAgent(
        IceRole.Controlling,
        pacingInterval: TimeSpan.FromMilliseconds(5),
        keepaliveInterval: TimeSpan.FromSeconds(15));

    Assert.Equal(TimeSpan.FromMilliseconds(5), agent.PacingInterval);
    Assert.Equal(TimeSpan.FromSeconds(15), agent.KeepaliveInterval);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenKeepaliveIntervalIsBelowTheTrFloor_Throws()
  {
    // RFC 8445 section 11: agents MUST NOT use a Tr value smaller than 15 seconds.
    Assert.Throws<ArgumentOutOfRangeException>(() => new IceAgent(IceRole.Controlling, keepaliveInterval: TimeSpan.FromSeconds(14)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenPacingIntervalIsBelowTheTaFloor_Throws()
  {
    // RFC 8445 section 14.2: transactions MUST NOT be sent more often than once every 5 ms.
    Assert.Throws<ArgumentOutOfRangeException>(() => new IceAgent(IceRole.Controlling, pacingInterval: TimeSpan.FromMilliseconds(4)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task DisposeAsync_WhenCalledTwice_DoesNotThrow()
  {
    var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await agent.StartAsync(cancellation.Token);

    await agent.DisposeAsync();
    await agent.DisposeAsync();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task OpenSelectedPair_BeforeAPairIsSelected_ReturnsNull()
  {
    var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await agent.StartAsync(cancellation.Token);

    Assert.Null(agent.OpenSelectedPair());
    await agent.DisposeAsync();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task RemoteCandidateLearned_WhenTheSubscriberThrows_TheAgentKeepsAnsweringInboundChecks()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    agent.RemoteCandidateLearned += _ => throw new InvalidOperationException("The subscriber always faults.");
    await agent.StartAsync(cancellation.Token);
    var local = agent.LocalCandidates.First(candidate => IPAddress.IsLoopback(candidate.Address));
    using var probe = new UdpClient(local.Address.AddressFamily);
    probe.Client.ReceiveTimeout = 10000;

    // The first probe faults the subscriber inside the receive path. A second probe must
    // still be answered, which proves the receive loop survived the throw.
    for (var attempt = 0; attempt < 2; attempt++)
    {
      var request = new StunMessage(
          StunMessageType.BindingRequest,
          StunMessage.GenerateTransactionId(),
          [
            StunAttribute.Create(StunAttributeType.Username, $"{agent.LocalUsernameFragment}:probeufrag"),
            StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
          ]);
      var datagram = request.WriteSigned(agent.LocalPassword, StunIntegrityAlgorithm.Sha1);
      probe.Send(datagram, datagram.Length, new IPEndPoint(local.Address, local.Port));

      var buffer = new byte[1024];
      var length = probe.Client.Receive(buffer, 0, buffer.Length, SocketFlags.None, out _);

      Assert.True(StunMessage.TryParse(buffer.AsSpan(0, length), agent.LocalPassword, true, out var response, out _));
      Assert.True(response.IsSuccessResponse);
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task StartAsync_AfterDisposeAsync_Throws()
  {
    var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await agent.StartAsync(cancellation.Token);
    var candidates = agent.LocalCandidates.Count;
    await agent.DisposeAsync();

    await Assert.ThrowsAsync<ObjectDisposedException>(() => agent.StartAsync(cancellation.Token));
    Assert.Equal(candidates, agent.LocalCandidates.Count);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task StartAsync_WhenCalledTwice_Throws()
  {
    var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await agent.StartAsync(cancellation.Token);
    var candidates = agent.LocalCandidates.Count;

    await Assert.ThrowsAsync<InvalidOperationException>(() => agent.StartAsync(cancellation.Token));
    Assert.Equal(candidates, agent.LocalCandidates.Count);
    await agent.DisposeAsync();
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task StartAsync_WhenTheCandidateSubscriberThrows_StartsAnyway()
  {
    var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    agent.LocalCandidateDiscovered += _ => throw new InvalidOperationException("The subscriber always faults.");
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

    await agent.StartAsync(cancellation.Token);

    Assert.NotEmpty(agent.LocalCandidates);
    await agent.DisposeAsync();
  }
}
