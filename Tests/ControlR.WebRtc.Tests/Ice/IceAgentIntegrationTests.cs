using System.Net;
using System.Net.Sockets;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Ice;

// Two full agents on one host complete ICE over the loopback candidates the gatherer only
// binds on request. The LAN pairs coexist; the test only requires that both agents conclude
// with the same nominated pair seen from opposite sides.
public class IceAgentIntegrationTests
{
  [Fact]
  public async Task AddRemoteCandidates_WhenNoPairCanEverForm_FaultsCompletionInsteadOfPacingForever()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await agent.StartAsync(cancellation.Token);

    // A remote candidate whose component no local candidate has leaves the checklist empty.
    var unmatched = new IceCandidate
    {
      Foundation = "1",
      ComponentId = 2,
      Priority = 2130706430u,
      Address = IPAddress.Loopback,
      Port = 54321,
      Type = IceCandidateType.Host,
    };
    agent.AddRemoteCandidates([unmatched], "remoteufrag", "remotepassword");

    await Assert.ThrowsAsync<IceConnectivityFailedException>(() => agent.Completion.WaitAsync(cancellation.Token));
    Assert.Equal(IceChecklistState.Failed, agent.ChecklistState);
  }

  [Fact]
  public async Task PairSelected_FiresOnceEvenWhenThePeerKeepsCheckingAfterCompletion()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);
    var selections = 0;
    var firstSelection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    answerer.PairSelected += _ =>
    {
      selections++;
      firstSelection.TrySetResult();
    };

    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);
    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);

    var answererPair = await answerer.Completion.WaitAsync(cancellation.Token);
    await offerer.Completion.WaitAsync(cancellation.Token);

    // The event is dispatched after the completion source is set, so wait for it explicitly.
    await firstSelection.Task.WaitAsync(cancellation.Token);
    Assert.Equal(1, selections);

    // Five signed checks from a socket the agent never learned. After conclusion inbound checks
    // are still answered, but they must not re-fire the selection event.
    var request = new StunMessage(
        StunMessageType.BindingRequest,
        StunMessage.GenerateTransactionId(),
        [
          StunAttribute.Create(StunAttributeType.Username, $"{answerer.LocalUsernameFragment}:probeufrag"),
          StunAttribute.Create(StunAttributeType.Priority, 1862270975u),
        ]);
    var datagram = request.WriteSigned(answerer.LocalPassword, StunIntegrityAlgorithm.Sha1);
    using var thirdSocket = new UdpClient(answererPair.Local.EndPoint.AddressFamily);
    for (var attempt = 0; attempt < 5; attempt++)
    {
      thirdSocket.Send(datagram, datagram.Length, answererPair.Local.EndPoint);
    }

    await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
    Assert.Equal(1, selections);
  }

  [Fact]
  public async Task TwoAgents_ConcludeWithTheSameNominatedPair()
  {
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using var offerer = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    await using var answerer = new IceAgent(IceRole.Controlled, includeLoopbackCandidates: true);

    await offerer.StartAsync(cancellation.Token);
    await answerer.StartAsync(cancellation.Token);

    answerer.AddRemoteCandidates(offerer.LocalCandidates, offerer.LocalUsernameFragment, offerer.LocalPassword);
    offerer.AddRemoteCandidates(answerer.LocalCandidates, answerer.LocalUsernameFragment, answerer.LocalPassword);

    var offererPair = await offerer.Completion.WaitAsync(cancellation.Token);
    var answererPair = await answerer.Completion.WaitAsync(cancellation.Token);

    Assert.Equal(IceChecklistState.Completed, offerer.ChecklistState);
    Assert.Equal(IceChecklistState.Completed, answerer.ChecklistState);
    Assert.True(offererPair.Nominated);
    Assert.True(answererPair.Nominated);
    Assert.Equal(offererPair.Local.EndPoint, answererPair.Remote.EndPoint);
    Assert.Equal(offererPair.Remote.EndPoint, answererPair.Local.EndPoint);
    Assert.Equal(IceCandidateType.Host, offererPair.Local.Type);
    Assert.Equal(IceCandidateType.Host, offererPair.Remote.Type);
  }
}
