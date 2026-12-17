using System.Net;
using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

public class IceCandidateTests
{
  [Theory]
  [InlineData(2130706431u, 1862270975u)]
  [InlineData(1694498815u, 1862270975u)]
  [InlineData(1862270975u, 1862270975u)]
  [InlineData(2130706430u, 1862270974u)]
  public void ComputeCheckPriority_ReplacesTheTypeByteWithThePeerReflexivePreference(uint priority, uint expected)
  {
    // RFC 8445 section 7.1.1. The inputs are the section 5.1.2.1 host, srflx, and prflx values
    // and the host value for component 2, which keeps the component term.
    var candidate = Build(IceCandidateType.Host) with { Priority = priority };

    Assert.Equal(expected, candidate.ComputeCheckPriority());
  }

  [Fact]
  public void ComputeFoundation_DifferentTypeOrBaseOrServer_GivesDifferentFoundations()
  {
    var reference = IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Parse("192.168.0.107"), IPAddress.Parse("192.0.2.1"));

    Assert.NotEqual(reference, IceCandidate.ComputeFoundation(IceCandidateType.Host, IPAddress.Parse("192.168.0.107"), IPAddress.Parse("192.0.2.1")));
    Assert.NotEqual(reference, IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Parse("192.168.0.108"), IPAddress.Parse("192.0.2.1")));
    Assert.NotEqual(reference, IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Parse("192.168.0.107"), IPAddress.Parse("192.0.2.2")));
    Assert.NotEqual(reference, IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Parse("192.168.0.107"), null));
  }

  [Fact]
  public void ComputeFoundation_SameInputs_GivesTheSameStableFoundation()
  {
    var first = IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Parse("192.168.0.107"), IPAddress.Parse("192.0.2.1"));
    var second = IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, IPAddress.Parse("192.168.0.107"), IPAddress.Parse("192.0.2.1"));

    Assert.Equal(first, second);
    Assert.Matches("^[0-9a-f]{16}$", first);
  }

  [Fact]
  public void ComputePriority_ComponentTwo_SubtractsOneFromTheComponentTerm()
  {
    Assert.Equal(2130706430u, IceCandidate.ComputePriority(IceCandidateType.Host, 65535, 2));
  }

  [Theory]
  [InlineData(IceCandidateType.Host, 2130706431u)]
  [InlineData(IceCandidateType.PeerReflexive, 1862270975u)]
  [InlineData(IceCandidateType.ServerReflexive, 1694498815u)]
  [InlineData(IceCandidateType.Relay, 16777215u)]
  public void ComputePriority_MatchesTheRfc8445FormulaForLocalPreference65535(IceCandidateType type, uint expected)
  {
    // RFC 8445 section 5.1.2.1 with local preference 65535 and component 1. The srflx value is
    // the priority of the RFC 8839 section 5.1 example line.
    Assert.Equal(expected, IceCandidate.ComputePriority(type, 65535, 1));
  }

  [Theory]
  [InlineData(0)]
  [InlineData(257)]
  public void ComputePriority_WhenComponentOutsideOneTo256_ThrowsArgumentOutOfRangeException(int componentId)
  {
    Assert.Throws<ArgumentOutOfRangeException>(() => IceCandidate.ComputePriority(IceCandidateType.Host, 65535, componentId));
  }

  [Fact]
  public void EndPoints_ProjectTheAddressAndPortFields()
  {
    var candidate = Build(IceCandidateType.ServerReflexive) with { RelatedAddress = IPAddress.Any, RelatedPort = 4000 };

    Assert.Equal(new IPEndPoint(IPAddress.Parse("192.168.0.107"), 45000), candidate.EndPoint);
    Assert.Equal(new IPEndPoint(IPAddress.Any, 4000), candidate.RelatedEndPoint);
  }

  [Fact]
  public void ToString_ExtensionsTail_IsAppendedVerbatim()
  {
    var candidate = Build(IceCandidateType.Host) with { Extensions = "generation 0" };

    Assert.Equal("candidate:1 1 udp 2130706431 192.168.0.107 45000 typ host generation 0", candidate.ToString());
  }

  [Fact]
  public void ToString_HostWithoutRelatedFields_WritesTheAttributeLine()
  {
    var candidate = Build(IceCandidateType.Host);

    Assert.Equal("candidate:1 1 udp 2130706431 192.168.0.107 45000 typ host", candidate.ToString());
  }

  [Fact]
  public void ToString_HostWithRelatedFields_ThrowsInvalidOperationException()
  {
    var candidate = Build(IceCandidateType.Host) with { RelatedAddress = IPAddress.Any, RelatedPort = 4000 };

    Assert.Throws<InvalidOperationException>(candidate.ToString);
  }

  [Fact]
  public void ToString_PeerReflexiveWithoutRelatedFields_OmitsTheBaseFields()
  {
    // A remote peer-reflexive candidate learned from an inbound request has a base the receiver
    // never learns. RFC 8445 section 7.3.1.3.
    var candidate = Build(IceCandidateType.PeerReflexive) with { Priority = 1862270975 };

    Assert.Equal("candidate:1 1 udp 1862270975 192.168.0.107 45000 typ prflx", candidate.ToString());
  }

  [Fact]
  public void ToString_ServerReflexiveWithoutRelatedFields_ThrowsInvalidOperationException()
  {
    var candidate = Build(IceCandidateType.ServerReflexive);

    Assert.Throws<InvalidOperationException>(candidate.ToString);
  }

  private static IceCandidate Build(IceCandidateType type)
  {
    return new IceCandidate
    {
      Foundation = "1",
      Priority = 2130706431,
      Address = IPAddress.Parse("192.168.0.107"),
      Port = 45000,
      Type = type,
    };
  }
}
