using System.Net;
using ControlR.WebRtc.Ice;
using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Ice;

public class IceConnectivityCheckTests
{
  private const string LocalUfrag = "LFRAG";
  private const string RemotePassword = "VOkJxbRl1RmTxUk/WvJxBt";
  private const string RemoteUfrag = "RFRAG";
  private const ulong TieBreaker = 0x932FF9B151263B36ul;

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenControlled_CarriesIceControlledAndNoIceControlling()
  {
    var request = IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlled), TieBreaker, false, LocalUfrag, RemoteUfrag);

    Assert.True(request.TryGetUInt64(StunAttributeType.IceControlled, out var tieBreaker));
    Assert.Equal(TieBreaker, tieBreaker);
    Assert.False(request.Contains(StunAttributeType.IceControlling));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenControlling_CarriesTheCheckAttributes()
  {
    var request = IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlling), TieBreaker, false, LocalUfrag, RemoteUfrag);

    Assert.True(request.IsRequest);
    Assert.True(request.TryGetString(StunAttributeType.Username, out var username));
    Assert.Equal("RFRAG:LFRAG", username);
    Assert.True(request.TryGetUInt32(StunAttributeType.Priority, out var priority));
    Assert.Equal(1862270975u, priority);
    Assert.True(request.TryGetUInt64(StunAttributeType.IceControlling, out var tieBreaker));
    Assert.Equal(TieBreaker, tieBreaker);
    Assert.False(request.Contains(StunAttributeType.UseCandidate));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenLocalIsServerReflexive_PriorityCarriesThePeerReflexivePreference()
  {
    var local = new IceCandidate
    {
      Foundation = "1",
      Priority = 1694498815,
      Address = IPAddress.Parse("203.0.113.9"),
      Port = 50000,
      Type = IceCandidateType.ServerReflexive,
      RelatedAddress = IPAddress.Parse("10.0.0.1"),
      RelatedPort = 45000,
    };
    var pair = new IceCandidatePair(local, RemoteHost(), IceRole.Controlling);

    var request = IceConnectivityCheck.BuildRequest(pair, TieBreaker, false, LocalUfrag, RemoteUfrag);

    Assert.True(request.TryGetUInt32(StunAttributeType.Priority, out var priority));
    Assert.Equal(1862270975u, priority);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenSentUnsignedButParsingRequiresIntegrity_Fails()
  {
    var request = IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlling), TieBreaker, false, LocalUfrag, RemoteUfrag);

    Assert.False(StunMessage.TryParse(request.Write(), RemotePassword, true, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenSignedButParsedWithTheWrongPassword_Fails()
  {
    var request = IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlling), TieBreaker, false, LocalUfrag, RemoteUfrag);
    var datagram = request.WriteSigned(RemotePassword, StunIntegrityAlgorithm.Sha1);

    Assert.False(StunMessage.TryParse(datagram, "wrong", true, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenSignedWithTheRemotePassword_RoundTripsThroughParsing()
  {
    var request = IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlling), TieBreaker, true, LocalUfrag, RemoteUfrag);

    var datagram = request.WriteSigned(RemotePassword, StunIntegrityAlgorithm.Sha1);

    Assert.True(StunMessage.TryParse(datagram, RemotePassword, true, out var parsed, out var error), error);
    Assert.True(parsed.IsRequest);
    Assert.True(parsed.Contains(StunAttributeType.Fingerprint));
    Assert.True(parsed.TryGetString(StunAttributeType.Username, out var username));
    Assert.Equal("RFRAG:LFRAG", username);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenUseCandidateOnControlled_ThrowsInvalidOperationException()
  {
    var exception = Assert.Throws<InvalidOperationException>(
        () => IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlled), TieBreaker, true, LocalUfrag, RemoteUfrag));

    Assert.Contains("controlled agent must not include USE-CANDIDATE", exception.Message);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void BuildRequest_WhenUseCandidate_CarriesAZeroLengthFlag()
  {
    var request = IceConnectivityCheck.BuildRequest(Pair(IceRole.Controlling), TieBreaker, true, LocalUfrag, RemoteUfrag);

    Assert.True(request.TryGetAttribute(StunAttributeType.UseCandidate, out var attribute));
    Assert.Equal(0, attribute.Length);
  }

  private static IceCandidate Host(string address, int port, uint priority, string foundation)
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

  private static IceCandidatePair Pair(IceRole localRole)
  {
    return new IceCandidatePair(Host("192.168.0.107", 45000, 2130706431, "1"), RemoteHost(), localRole);
  }

  private static IceCandidate RemoteHost()
  {
    return Host("192.168.0.108", 45001, 1694498815, "2");
  }
}
