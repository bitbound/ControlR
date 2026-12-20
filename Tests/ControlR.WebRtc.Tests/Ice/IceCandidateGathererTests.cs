using System.Net;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;
using ControlR.WebRtc.Tests.Turn;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Ice;

public class IceCandidateGathererTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherHostCandidates_ExcludesLoopbackAndLinkLocalAndCarriesTheHostFields()
  {
    var gathered = IceCandidateGatherer.GatherHostCandidates();
    try
    {
      Assert.NotEmpty(gathered);
      foreach (var host in gathered)
      {
        var candidate = host.Candidate;
        Assert.False(IPAddress.IsLoopback(candidate.Address));
        Assert.False(candidate.Address.IsIPv6LinkLocal);
        Assert.NotEqual(IceCandidateType.ServerReflexive, candidate.Type);
        Assert.Equal(IceCandidateType.Host, candidate.Type);
        Assert.InRange(candidate.Priority, 1u, 2130706431u);
        Assert.Equal(IceCandidate.ComputeFoundation(IceCandidateType.Host, candidate.Address, null), candidate.Foundation);
        Assert.Null(candidate.RelatedAddress);
        Assert.True(candidate.Port > 0);
      }
    }
    finally
    {
      await DisposeAllAsync(gathered);
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherHostCandidates_WhenLoopbackIncluded_IncludesLoopback()
  {
    var gathered = IceCandidateGatherer.GatherHostCandidates(includeLoopback: true);
    try
    {
      Assert.Contains(gathered, static host => host.Candidate.Address.Equals(IPAddress.Loopback));
    }
    finally
    {
      await DisposeAllAsync(gathered);
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherHostCandidates_WhenTheHostHasSeveralAddresses_GivesEachADistinctPriority()
  {
    // RFC 8445 section 5.1.2.1: the local preference MUST be unique among same-type candidates
    // of one component, and the priorities inherit that uniqueness.
    var gathered = IceCandidateGatherer.GatherHostCandidates(includeLoopback: true);
    try
    {
      Assert.NotEmpty(gathered);
      Assert.Equal(gathered.Count, gathered.Select(static host => host.Candidate.Priority).Distinct().Count());
    }
    finally
    {
      await DisposeAllAsync(gathered);
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherRelayedAsync_WhenTheServerAllocates_BuildsTheRelayCandidateFromTheRelayedAddress()
  {
    // RFC 8445 section 5.1.1.2 makes the XOR-RELAYED-ADDRESS the candidate, and section 3 makes
    // its related address the mapped address of the same response.
    await using var server = new FakeTurnServer();
    server.Start();
    await using var clientTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var host = new GatheredHostCandidate(clientTransport, HostCandidateFor(clientTransport));

    var relayed = await IceCandidateGatherer.GatherRelayedAsync(host, new TurnServer(server.EndPoint, "user", "pass"), timeout.Token, localPreference: 100);
    await using var allocation = relayed?.Transport ?? throw new InvalidOperationException("The allocation was expected to succeed.");

    var candidate = relayed.Candidate;
    Assert.Equal(IceCandidateType.Relay, candidate.Type);
    Assert.Equal(server.RelayedEndPoint, candidate.EndPoint);
    Assert.Equal(allocation.BaseEndPoint, candidate.RelatedEndPoint);
    Assert.Equal(IceCandidate.ComputePriority(IceCandidateType.Relay, 100, 1), candidate.Priority);
    Assert.Equal(IceCandidate.ComputeFoundation(IceCandidateType.Relay, server.RelayedEndPoint.Address, server.EndPoint.Address), candidate.Foundation);
    Assert.EndsWith($" typ relay raddr {IPAddress.Loopback} rport {allocation.BaseEndPoint.Port}", candidate.ToString(), StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherRelayedAsync_WhenTheServerRejectsTheCredentials_ReturnsNull()
  {
    await using var server = new FakeTurnServer(rejectCredentials: true);
    server.Start();
    await using var clientTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var host = new GatheredHostCandidate(clientTransport, HostCandidateFor(clientTransport));

    var relayed = await IceCandidateGatherer.GatherRelayedAsync(host, new TurnServer(server.EndPoint, "user", "wrong"), timeout.Token);

    Assert.Null(relayed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherServerReflexiveAsync_WhenServerEchoesTheSource_BuildsTheCandidateFromTheMappedAddress()
  {
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var clientTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    await using var serverTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    clientTransport.Start();
    serverTransport.RequestReceived += (message, remote) =>
    {
      var response = new StunMessage(
          StunMessageType.BindingSuccessResponse,
          message.TransactionId,
          [StunAttribute.XorMappedAddress(remote, message.TransactionId.ToArray())]);
      serverTransport.Send(response, remote);
    };
    serverTransport.Start();

    var host = new GatheredHostCandidate(clientTransport, HostCandidateFor(clientTransport));
    var srflx = await IceCandidateGatherer.GatherServerReflexiveAsync(host, serverTransport.LocalEndPoint, timeout.Token);

    Assert.NotNull(srflx);
    Assert.Equal(IceCandidateType.ServerReflexive, srflx!.Type);
    Assert.Equal(IPAddress.Loopback, srflx.Address);
    Assert.Equal(clientTransport.LocalEndPoint.Port, srflx.Port);
    Assert.Equal(clientTransport.LocalEndPoint, srflx.RelatedEndPoint);
    Assert.Equal(1694498815u, srflx.Priority);
    Assert.Equal(
        IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Loopback, IPAddress.Loopback),
        srflx.Foundation);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherServerReflexiveAsync_WhenServerIsSilent_ReturnsNullWhenTheDeadlinePasses()
  {
    using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
    await using var clientTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    await using var serverTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    clientTransport.Start();
    serverTransport.Start();

    var host = new GatheredHostCandidate(clientTransport, HostCandidateFor(clientTransport));
    var srflx = await IceCandidateGatherer.GatherServerReflexiveAsync(host, serverTransport.LocalEndPoint, timeout.Token);

    Assert.Null(srflx);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public async Task GatherServerReflexiveAsync_WhenServerRejects_ReturnsNull()
  {
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var clientTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    await using var serverTransport = new IceUdpTransport(new IPEndPoint(IPAddress.Loopback, 0));
    clientTransport.Start();
    serverTransport.RequestReceived += (message, remote) =>
    {
      var error = new StunMessage(
          StunMessageType.BindingErrorResponse,
          message.TransactionId,
          [StunAttribute.ErrorCode(401, "Unauthorized")]);
      serverTransport.Send(error, remote);
    };
    serverTransport.Start();

    var host = new GatheredHostCandidate(clientTransport, HostCandidateFor(clientTransport));
    var srflx = await IceCandidateGatherer.GatherServerReflexiveAsync(host, serverTransport.LocalEndPoint, timeout.Token);

    Assert.Null(srflx);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("2001:db8::1", true)]
  [InlineData("192.0.2.1", true)]
  [InlineData("fe80::1", false)]
  [InlineData("169.254.1.1", false)]
  [InlineData("fec0::1", false)]
  [InlineData("::192.0.2.1", false)]
  [InlineData("::ffff:192.0.2.1", false)]
  [InlineData("127.0.0.1", false)]
  [InlineData("::1", false)]
  public void IsGatherableAddress_AppliesTheRfc8445Section5111Exclusions(string address, bool gatherable)
  {
    Assert.Equal(gatherable, IceCandidateGatherer.IsGatherableAddress(IPAddress.Parse(address), includeLoopback: false));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("127.0.0.1")]
  public void IsGatherableAddress_WhenLoopbackIsIncluded_AcceptsLoopbackAddresses(string address)
  {
    Assert.True(IceCandidateGatherer.IsGatherableAddress(IPAddress.Parse(address), includeLoopback: true));
  }

  private static async Task DisposeAllAsync(IReadOnlyList<GatheredHostCandidate> gathered)
  {
    foreach (var host in gathered)
    {
      await host.Transport.DisposeAsync();
    }
  }

  private static IceCandidate HostCandidateFor(IceUdpTransport transport)
  {
    return new IceCandidate
    {
      Foundation = "1",
      Priority = 2130706431,
      Address = transport.LocalEndPoint.Address,
      Port = transport.LocalEndPoint.Port,
      Type = IceCandidateType.Host,
    };
  }
}
