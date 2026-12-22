using System.Net;
using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

public class IceCandidateParserTests
{
  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("2")]
  [InlineData("0")]
  [InlineData("1a")]
  public void TryParse_ComponentIdOtherThanOne_Fails(string component)
  {
    Assert.False(IceCandidateParser.TryParse($"candidate:1 {component} udp 1 192.0.2.1 5000 typ host", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_DigitFieldsWithLeadingZeros_AreAcceptedAndNormalized()
  {
    // The 1*DIGIT productions of RFC 8839 section 5.1 admit leading zeros within their digit
    // bounds, so the limit is the parsed value and the serializer normalizes the field.
    Assert.True(IceCandidateParser.TryParse("candidate:1 01 udp 0213070643 192.0.2.1 00080 typ host", out var candidate, out _));

    Assert.Equal(1, candidate!.ComponentId);
    Assert.Equal(213070643u, candidate.Priority);
    Assert.Equal(80, candidate.Port);
    Assert.Equal("candidate:1 1 udp 213070643 192.0.2.1 80 typ host", candidate.ToString());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_DuplicateRaddr_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ srflx raddr 192.0.2.9 raddr 192.0.2.10 rport 4000", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Extensions_ArePreservedForRoundTrip()
  {
    Assert.True(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ host generation 0 ufrag abcd network-id 3", out var candidate, out _));

    Assert.Equal("generation 0 ufrag abcd network-id 3", candidate!.Extensions);
    Assert.Equal("candidate:1 1 udp 1 192.0.2.1 5000 typ host generation 0 ufrag abcd network-id 3", candidate.ToString());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_ExtensionValueWithPrintableNonTokenCharacters_Accepts()
  {
    // extension-att-value of RFC 8839 section 5.1 is *VCHAR, which admits ':' although the
    // RFC 4566 token set does not.
    Assert.True(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ host ufrag ab:cd", out var candidate, out _));

    Assert.Equal("ufrag ab:cd", candidate!.Extensions);
    Assert.Equal("candidate:1 1 udp 1 192.0.2.1 5000 typ host ufrag ab:cd", candidate.ToString());
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("")]
  [InlineData("123456789012345678901234567890123")]
  [InlineData("bad foundation")]
  [InlineData("bad_foundation")]
  public void TryParse_FoundationOutsideOneTo32IceChars_Fails(string foundation)
  {
    Assert.False(IceCandidateParser.TryParse($"candidate:{foundation} 1 udp 1 192.0.2.1 5000 typ host", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_FqdnAddress_Fails()
  {
    // The RFC makes an agent ignore candidates carrying FQDNs.
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 host.example.com 5000 typ host", out _, out var error));
    Assert.Contains("FQDN", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_HostWithRelatedAddress_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ host raddr 192.0.2.9 rport 4000", out _, out var error));
    Assert.Contains("host candidate", error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Host_PopulatesEveryField()
  {
    Assert.True(IceCandidateParser.TryParse("candidate:1 1 udp 2130706431 192.168.0.107 45000 typ host", out var candidate, out _));

    Assert.Equal("1", candidate!.Foundation);
    Assert.Equal(1, candidate.ComponentId);
    Assert.Equal(2130706431u, candidate.Priority);
    Assert.Equal(IPAddress.Parse("192.168.0.107"), candidate.Address);
    Assert.Equal(45000, candidate.Port);
    Assert.Equal(IceCandidateType.Host, candidate.Type);
    Assert.Null(candidate.RelatedAddress);
    Assert.Null(candidate.RelatedPort);
    Assert.Equal(string.Empty, candidate.Extensions);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Ipv6Address_IsAccepted()
  {
    Assert.True(IceCandidateParser.TryParse("candidate:1 1 udp 1 2001:db8:1234:5678:11:2233:4455:6677 5000 typ host", out var candidate, out _));

    Assert.Equal(IPAddress.Parse("2001:db8:1234:5678:11:2233:4455:6677"), candidate!.Address);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Ipv6WithZone_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 fe80::1%eth0 5000 typ host", out _, out _));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("0")]
  [InlineData("65536")]
  [InlineData("abc")]
  public void TryParse_PortOutsideOneTo65535_Fails(string port)
  {
    Assert.False(IceCandidateParser.TryParse($"candidate:1 1 udp 1 192.0.2.1 {port} typ host", out _, out _));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("0")]
  [InlineData("2147483648")]
  [InlineData("99999999999")]
  public void TryParse_PriorityOutsideOneTo2Power31MinusOne_Fails(string priority)
  {
    Assert.False(IceCandidateParser.TryParse($"candidate:1 1 udp {priority} 192.0.2.1 5000 typ host", out _, out _));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("prflx", IceCandidateType.PeerReflexive)]
  [InlineData("relay", IceCandidateType.Relay)]
  public void TryParse_ReflexiveAndRelayTypes_AreAccepted(string token, IceCandidateType expected)
  {
    Assert.True(IceCandidateParser.TryParse($"candidate:3 1 udp 100 2001:db8::3 45664 typ {token} raddr 2001:db8::1 rport 3478", out var candidate, out _));

    Assert.Equal(expected, candidate!.Type);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_ReflexiveWithOnlyRaddr_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ srflx raddr 192.0.2.9", out _, out _));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("typ srflx", "requires both raddr and rport")]
  public void TryParse_ReflexiveWithoutRelatedFields_Fails(string tail, string expectedError)
  {
    Assert.False(IceCandidateParser.TryParse($"candidate:1 1 udp 1 192.0.2.1 5000 {tail}", out _, out var error));
    Assert.Contains(expectedError, error, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_RelatedAddressWrongFamily_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ srflx raddr 2001:db8::1 rport 4000", out _, out var error));
    Assert.Contains("family", error, StringComparison.Ordinal);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("65536")]
  [InlineData("abc")]
  public void TryParse_RelatedPortOutsideZeroTo65535_Fails(string rport)
  {
    Assert.False(IceCandidateParser.TryParse($"candidate:1 1 udp 1 192.0.2.1 5000 typ srflx raddr 192.0.2.9 rport {rport}", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_RelatedPortZero_IsAccepted()
  {
    // The exact shape libwebrtc puts on every server-reflexive candidate it advertises.
    Assert.True(IceCandidateParser.TryParse("candidate:1525136109 1 udp 1677729535 192.168.0.7 57401 typ srflx raddr 0.0.0.0 rport 0", out var candidate, out _));

    Assert.Equal(IceCandidateType.ServerReflexive, candidate!.Type);
    Assert.Equal(new IPEndPoint(IPAddress.Any, 0), candidate.RelatedEndPoint);
    Assert.Equal("candidate:1525136109 1 udp 1677729535 192.168.0.7 57401 typ srflx raddr 0.0.0.0 rport 0", candidate.ToString());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_Rfc8839ExampleServerReflexive_PopulatesTheRelatedEndpoint()
  {
    // The attribute text of the RFC 8839 section 5.1 example, whose priority 1694498815 is the
    // RFC 8445 section 5.1.2.1 formula for srflx with local preference 65535 and component 1.
    Assert.True(IceCandidateParser.TryParse("a=candidate:2 1 UDP 1694498815 192.0.2.3 45664 typ srflx raddr 203.0.113.141 rport 8998", out var candidate, out _));

    Assert.Equal(IceCandidateType.ServerReflexive, candidate!.Type);
    Assert.Equal(new IPEndPoint(IPAddress.Parse("203.0.113.141"), 8998), candidate.RelatedEndPoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_RoundTripsEveryAcceptedShape()
  {
    string[] lines =
    [
      "candidate:1 1 udp 2130706431 192.168.0.107 45000 typ host",
      "candidate:2 1 udp 1694498815 192.0.2.3 45664 typ srflx raddr 203.0.113.141 rport 8998",
      "candidate:3 1 udp 33554431 2001:db8::3 45664 typ prflx raddr 2001:db8::1 rport 3478 ufrag abcd",
    ];

    foreach (var line in lines)
    {
      Assert.True(IceCandidateParser.TryParse(line, out var candidate, out _));
      Assert.Equal(line, candidate!.ToString());
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_TcpTransport_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 tcp 1 192.0.2.1 5000 typ host", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_TrailingExtensionWithoutValue_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ host generation", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_UnknownCandidateType_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 typ qprx", out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_UppercaseGrammarTokens_AreAcceptedAndSerializeLowercase()
  {
    Assert.True(IceCandidateParser.TryParse("candidate:1 1 UDP 1 192.0.2.1 5000 TYP HOST", out var candidate, out _));

    Assert.Equal("candidate:1 1 udp 1 192.0.2.1 5000 typ host", candidate!.ToString());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WithoutTheCandidatePrefix_IsAccepted()
  {
    Assert.True(IceCandidateParser.TryParse("1 1 udp 1 192.0.2.1 5000 typ host", out var candidate, out _));

    Assert.Equal(IceCandidateType.Host, candidate!.Type);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WithoutTyp_Fails()
  {
    Assert.False(IceCandidateParser.TryParse("candidate:1 1 udp 1 192.0.2.1 5000 host", out _, out var error));
    Assert.Contains("typ", error, StringComparison.Ordinal);
  }
}
