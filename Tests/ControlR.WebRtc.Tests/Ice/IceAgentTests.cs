using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

public class IceAgentTests
{
  [Fact]
  public async Task Constructor_WhenIntervalsSitOnTheFloors_AcceptsThem()
  {
    await using var agent = new IceAgent(
        IceRole.Controlling,
        pacingInterval: TimeSpan.FromMilliseconds(5),
        keepaliveInterval: TimeSpan.FromSeconds(15));

    Assert.Equal(TimeSpan.FromMilliseconds(5), agent.PacingInterval);
    Assert.Equal(TimeSpan.FromSeconds(15), agent.KeepaliveInterval);
  }

  [Fact]
  public void Constructor_WhenKeepaliveIntervalIsBelowTheTrFloor_Throws()
  {
    // RFC 8445 section 11: agents MUST NOT use a Tr value smaller than 15 seconds.
    Assert.Throws<ArgumentOutOfRangeException>(() => new IceAgent(IceRole.Controlling, keepaliveInterval: TimeSpan.FromSeconds(14)));
  }

  [Fact]
  public void Constructor_WhenPacingIntervalIsBelowTheTaFloor_Throws()
  {
    // RFC 8445 section 14.2: transactions MUST NOT be sent more often than once every 5 ms.
    Assert.Throws<ArgumentOutOfRangeException>(() => new IceAgent(IceRole.Controlling, pacingInterval: TimeSpan.FromMilliseconds(4)));
  }

  [Fact]
  public async Task DisposeAsync_WhenCalledTwice_DoesNotThrow()
  {
    var agent = new IceAgent(IceRole.Controlling, includeLoopbackCandidates: true);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await agent.StartAsync(cancellation.Token);

    await agent.DisposeAsync();
    await agent.DisposeAsync();
  }

  [Fact]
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

  [Fact]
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
}
