using System.Net;
using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

public class IceCandidatePairTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void BaseEndPoint_IsTheBaseOfTheLocalCandidate()
  {
    var host = new IceCandidatePair(Host(2130706431, "10.0.0.1", 40000), Host(1694498815, "10.0.0.2", 9), IceRole.Controlling);
    var reflexive = new IceCandidatePair(ServerReflexive("10.0.0.99", 50000, "10.0.0.1", 40000), Host(1694498815, "10.0.0.2", 9), IceRole.Controlling);

    Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 40000), host.BaseEndPoint);
    Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 40000), reflexive.BaseEndPoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ComputePriority_MatchesTheRfc8445Formula()
  {
    // RFC 8445 section 6.1.2.3 with G the priority provided by the controlling agent and D the
    // priority provided by the controlled agent: 2^32*MIN(G,D) + 2*MAX(G,D) + (G>D?1:0). The
    // large pair is the host priority against the RFC 8839 section 5.1 example srflx priority.
    Assert.Equal(7277816997797167103UL, IceCandidatePair.ComputePriority(2130706431, 1694498815));
    Assert.Equal(429496730001UL, IceCandidatePair.ComputePriority(200, 100));
    Assert.Equal(429496730000UL, IceCandidatePair.ComputePriority(100, 200));
    Assert.Equal(429496729800UL, IceCandidatePair.ComputePriority(100, 100));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenAddressFamiliesDiffer_ThrowsArgumentException()
  {
    var local = Host(2130706431, "10.0.0.1");
    var remote = new IceCandidate
    {
      Foundation = "2",
      Priority = 1694498815,
      Address = IPAddress.IPv6Any,
      Port = 9,
      Type = IceCandidateType.Host,
    };

    var exception = Assert.Throws<ArgumentException>(() => new IceCandidatePair(local, remote, IceRole.Controlling));
    Assert.Contains("same IP address family", exception.Message);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenComponentIdsDiffer_ThrowsArgumentException()
  {
    var local = Host(2130706431, "10.0.0.1");
    var remote = Host(1694498815, "10.0.0.2", 9) with { ComponentId = 2 };

    var exception = Assert.Throws<ArgumentException>(() => new IceCandidatePair(local, remote, IceRole.Controlling));
    Assert.Contains("same component", exception.Message);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Equality_WhenLocalCandidatesDifferOnlyByReflexiveTypeWithTheSameBase_ComparesEqual()
  {
    // RFC 8445 section 6.1.2.4: two pairs are redundant when their local candidates have the
    // same base and their remote candidates are identical. The checklist keeps the reflexive
    // candidate, so identity compares bases.
    var viaHost = new IceCandidatePair(Host(2130706431, "10.0.0.1", 40000), Host(1694498815, "10.0.0.2", 9), IceRole.Controlling);
    var viaReflexive = new IceCandidatePair(ServerReflexive("10.0.0.99", 50000, "10.0.0.1", 40000), Host(1694498815, "10.0.0.2", 9), IceRole.Controlling);

    Assert.Equal(viaHost, viaReflexive);
    Assert.Equal(viaHost.GetHashCode(), viaReflexive.GetHashCode());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Equality_WhenRemoteTransportAddressDiffers_ComparesNotEqual()
  {
    var first = new IceCandidatePair(Host(2130706431, "10.0.0.1", 40000), Host(1694498815, "10.0.0.2", 9), IceRole.Controlling);
    var second = new IceCandidatePair(Host(2130706431, "10.0.0.1", 40000), Host(1694498815, "10.0.0.2", 10), IceRole.Controlling);

    Assert.NotEqual(first, second);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Foundation_CombinesTheLocalAndRemoteCandidateFoundations()
  {
    var pair = new IceCandidatePair(Host(2130706431, "10.0.0.1", 40000, foundation: "localf"), Host(1694498815, "10.0.0.2", 9, foundation: "remotef"), IceRole.Controlling);

    Assert.Equal("localf|remotef", pair.Foundation);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Priority_ComputedByEitherAgentForTheSamePair_IsIdentical()
  {
    var localHost = Host(2130706431, "10.0.0.1");
    var remoteSrflx = ServerReflexive("203.0.113.9", 50000, "10.0.0.2", 45000);
    var controllingView = new IceCandidatePair(localHost, remoteSrflx, IceRole.Controlling);
    var controlledView = new IceCandidatePair(remoteSrflx, localHost, IceRole.Controlled);

    Assert.Equal(7277816997797167103UL, controllingView.Priority);
    Assert.Equal(controllingView.Priority, controlledView.Priority);
  }

  private static IceCandidate Host(uint priority, string address, int port = 45000, string foundation = "1")
  {
    return new IceCandidate
    {
      Foundation = foundation,
      Priority = priority,
      Address = IPAddress.Parse(address),
      Port = port,
      Type = IceCandidateType.Host,
    };
  }

  private static IceCandidate ServerReflexive(string address, int port, string baseAddress, int basePort)
  {
    return new IceCandidate
    {
      Foundation = "3",
      Priority = IceCandidate.ComputePriority(IceCandidateType.ServerReflexive, 65535, 1),
      Address = IPAddress.Parse(address),
      Port = port,
      Type = IceCandidateType.ServerReflexive,
      RelatedAddress = IPAddress.Parse(baseAddress),
      RelatedPort = basePort,
    };
  }
}
