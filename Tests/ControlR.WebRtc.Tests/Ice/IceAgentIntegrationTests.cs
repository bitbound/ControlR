using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

// Two full agents on one host complete ICE over the loopback candidates the gatherer only
// binds on request. The LAN pairs coexist; the test only requires that both agents conclude
// with the same nominated pair seen from opposite sides.
public class IceAgentIntegrationTests
{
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
