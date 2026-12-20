using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Tests.Sdp;

public class SdpParserTests
{
  // Shape derived from the RFC 8841 section 13.1 offer example. Browsers place the ICE
  // credentials and fingerprint at session level. RFC 8839 section 5.4 and RFC 8122 section 5
  // allow that scope, while the RFC 9429 examples use media level. The fingerprint keeps the
  // RFC's printed line wrap so the fold tolerance stays pinned.
  private const string Rfc8841Offer = """
        v=0
        o=- 1234567890 1 IN IP4 127.0.0.1
        s=-
        t=0 0
        a=ice-options:trickle ice2
        a=ice-ufrag:7sFv
        a=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT2
        a=fingerprint:SHA-256 12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD:B9:B1:3F:82:18:3B:54:02:12:DF:
         3E:5D:49:6B:19:E5:7C:AB:4A:AD
        a=group:BUNDLE 0
        m=application 54111 UDP/DTLS/SCTP webrtc-datachannel
        c=IN IP6 2001:DB8::A8FD
        a=mid:0
        a=tls-id:abc3de65cddef001be82
        a=setup:actpass
        a=sctp-port:5000
        a=max-message-size:100000
        """;

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ParseSerializeRoundTrip_PreservesAllFields()
  {
    var parsed = SdpParser.Parse(Rfc8841Offer, RTCSdpType.Offer);

    var reparsed = SdpParser.Parse(SdpSerializer.Serialize(parsed), RTCSdpType.Offer);

    Assert.Equal(parsed, reparsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ParseSerializeRoundTrip_WhenIceLiteOffer_DropsIceLiteBecauseGenerationForbidsIt()
  {
    var parsed = SdpParser.Parse(Rfc8841Offer, RTCSdpType.Offer) with { IceLite = true };

    var reparsed = SdpParser.Parse(SdpSerializer.Serialize(parsed), RTCSdpType.Offer);

    Assert.True(parsed.IceLite);
    Assert.DoesNotContain("a=ice-lite", SdpSerializer.Serialize(parsed));
    Assert.False(reparsed.IceLite);
    Assert.Equal(parsed with { IceLite = false }, reparsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ParseSerializeRoundTrip_WhenMaxMessageSizeAbsent_StaysAtTheDefault()
  {
    var parsed = SdpParser.Parse(WithoutLine("a=max-message-size"), RTCSdpType.Offer);

    var reparsed = SdpParser.Parse(SdpSerializer.Serialize(parsed), RTCSdpType.Offer);

    Assert.Equal(parsed, reparsed);
    Assert.Equal(65536ul, reparsed.MaxMessageSize);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ParseSerializeRoundTrip_WithPassiveAnswerRole_Survives()
  {
    var parsed = SdpParser.Parse(Rfc8841Offer, RTCSdpType.Offer) with { Setup = SdpSetupRole.Passive };

    var reparsed = SdpParser.Parse(SdpSerializer.Serialize(parsed), RTCSdpType.Answer);

    Assert.Equal(parsed, reparsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_Rfc8841Offer_ExtractsAllFields()
  {
    var model = SdpParser.Parse(Rfc8841Offer, RTCSdpType.Offer);

    Assert.Equal("0", model.Mid);
    Assert.Equal((ushort)5000, model.SctpPort);
    Assert.Equal(100000ul, model.MaxMessageSize);
    Assert.Equal("7sFv", model.IceUfrag);
    Assert.Equal("dOTZKZNVlO9RSGsEGM63JXT2", model.IcePwd);
    Assert.Equal("abc3de65cddef001be82", model.TlsId);
    Assert.Equal(SdpSetupRole.Actpass, model.Setup);
    Assert.Equal("1234567890", model.OriginSessionId);
    Assert.Equal(1ul, model.OriginSessionVersion);
    Assert.Equal("sha-256", model.Fingerprint.Algorithm);
    Assert.Equal(32, model.Fingerprint.Digest.Length);
    Assert.Equal(0x12, model.Fingerprint.Digest[0]);
    Assert.Equal(0xDF, model.Fingerprint.Digest[1]);
    Assert.Equal(0x4A, model.Fingerprint.Digest[^2]);
    Assert.Equal(0xAD, model.Fingerprint.Digest[^1]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenAnswerCarriesActive_Succeeds()
  {
    var sdp = Rfc8841Offer.Replace("a=setup:actpass", "a=setup:active", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Answer);

    Assert.Equal(SdpSetupRole.Active, model.Setup);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenAnswerCarriesActpass_ReturnsFalse()
  {
    var parsed = SdpParser.TryParse(Rfc8841Offer, RTCSdpType.Answer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("actpass", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenAudioSectionPresent_ReturnsFalse()
  {
    var sdp = Rfc8841Offer + "\r\nm=audio 9 UDP/TLS/RTP/SAVPF 96";

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("m=audio", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenBundleGroupListsExtraMids_Parses()
  {
    var sdp = Rfc8841Offer.Replace("a=group:BUNDLE 0", "a=group:BUNDLE 0 1", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("0", model.Mid);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenBundleGroupOmitsDataMid_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=group:BUNDLE 0", "a=group:BUNDLE 1", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("BUNDLE", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenCredentialsAtMediaLevel_Parses()
  {
    var sdp = """
            v=0
            o=- 1234567890 1 IN IP4 127.0.0.1
            s=-
            t=0 0
            m=application 9 UDP/DTLS/SCTP webrtc-datachannel
            c=IN IP4 0.0.0.0
            a=mid:d1
            a=ice-ufrag:7sFv
            a=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT2
            a=fingerprint:sha-256 7B:8B:F0:65:5F:78:E2:51:3B:AC:6F:F3:3F:46:1B:35:DC:B8:5F:64:1A:24:C2:43:F0:A1:58:D0:A1:2C:19:08
            a=setup:actpass
            a=sctp-port:5000
            """;

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("d1", model.Mid);
    Assert.Equal(SdpSetupRole.Actpass, model.Setup);
    Assert.Equal(0x7B, model.Fingerprint.Digest[0]);
    Assert.Equal(65536ul, model.MaxMessageSize);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenDataAttributeDuplicated_ReturnsFalse()
  {
    var sdp = Rfc8841Offer + "\r\na=sctp-port:6000";

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("Duplicate", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenDataSectionPortIsNotNumeric_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("m=application 54111", "m=application banana", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenDataSectionPortIsZero_TreatedAsNotOffered()
  {
    var sdp = Rfc8841Offer.Replace("m=application 54111", "m=application 0", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("No offered", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenEndOfCandidatesEmbedded_Parses()
  {
    var sdp = Rfc8841Offer + "\r\na=end-of-candidates";

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("0", model.Mid);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFingerprintDigestHasOddOctetLength_ReturnsFalse()
  {
    var sdp = WithoutLine("a=fingerprint") + "\r\na=fingerprint:sha-256 " + string.Join(':', Enumerable.Repeat("D", 32));

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("sha-256 DE:AD")]
  [InlineData("md5 AB:CD")]
  public void Parse_WhenFingerprintDigestShapeInvalid_ReturnsFalse(string digest)
  {
    var sdp = WithoutLine("a=fingerprint") + "\r\na=fingerprint:" + digest;

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFingerprintDuplicatedInSameScope_ReturnsFalse()
  {
    var sha1 = "\r\na=fingerprint:sha-1 " + string.Join(':', Enumerable.Repeat("AB", 20));

    var parsed = SdpParser.TryParse(Rfc8841Offer + sha1 + sha1, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("Duplicate", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFingerprintMissing_ReturnsFalse()
  {
    var sdp = WithoutLine("a=fingerprint");

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("fingerprint", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFingerprintOnlySha1Present_ReturnsFalse()
  {
    var sdp = WithoutLine("a=fingerprint") + "\r\na=fingerprint:sha-1 " + string.Join(':', Enumerable.Repeat("AB", 20));

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("sha-256", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFingerprintSameAlgorithmInBothScopes_MediaWins()
  {
    var sdp = Rfc8841Offer + "\r\na=fingerprint:sha-256 " + string.Join(':', Enumerable.Repeat("AB", 32));

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal(0xAB, model.Fingerprint.Digest[0]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFingerprintsOfDifferentAlgorithmsShareScope_Parses()
  {
    var sdp = WithoutLine("a=fingerprint")
        + "\r\na=fingerprint:sha-256 " + string.Join(':', Enumerable.Repeat("CD", 32))
        + "\r\na=fingerprint:sha-1 " + string.Join(':', Enumerable.Repeat("AB", 20));

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("sha-256", model.Fingerprint.Algorithm);
    Assert.Equal(0xCD, model.Fingerprint.Digest[0]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenFoldLineFollowsBlankLine_StillJoinsTheLogicalLineBeforeIt()
  {
    var sdp = Rfc8841Offer.Replace("a=sctp-port:5000", "a=sctp-port:500\n\n 0", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal((ushort)5000, model.SctpPort);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenGroupAtMediaLevel_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=mid:0", "a=mid:0\na=group:BUNDLE 0", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("session-level", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenIceLiteAtMediaLevel_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=mid:0", "a=mid:0\na=ice-lite", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("session-level", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenIceLitePresent_ParsesWithIceLiteSet()
  {
    var sdp = Rfc8841Offer.Replace("t=0 0", "t=0 0\na=ice-lite", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.True(model.IceLite);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenIceOptionsHasInvalidTag_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=ice-options:trickle ice2", "a=ice-options:trickle! ice2", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("ice-options", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenIceOptionsPresent_ParsesTags()
  {
    var model = SdpParser.Parse(Rfc8841Offer, RTCSdpType.Offer);

    Assert.Equal<IEnumerable<string>>(["trickle", "ice2"], model.IceOptions);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("abc")]
  [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!")]
  [InlineData("dOTZKZNVlO9RSGsEGM63JXT2=")]
  public void Parse_WhenIcePwdMalformed_ReturnsFalse(string pwd)
  {
    var sdp = Rfc8841Offer.Replace("a=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT2", "a=ice-pwd:" + pwd, StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("ice-pwd", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenIceUfragTooShort_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=ice-ufrag:7sFv", "a=ice-ufrag:ab1", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("ice-ufrag", error);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("crypto")]
  [InlineData("key-mgmt")]
  public void Parse_WhenJsepForbiddenAttributePresent_ReturnsFalse(string attribute)
  {
    var sdp = Rfc8841Offer + "\r\na=" + attribute + ":1 FIPS-HMAC-SHA1_80:0x000000000000000000000000";

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains(attribute, error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMaxMessageSizeAtSessionLevel_ReturnsFalse()
  {
    var sdp = WithoutLine("a=max-message-size").Replace("t=0 0", "t=0 0\na=max-message-size:100000", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("media-level", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMaxMessageSizeExceedsUInt32_Parses()
  {
    var sdp = Rfc8841Offer.Replace("a=max-message-size:100000", "a=max-message-size:4294967296", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal(4294967296ul, model.MaxMessageSize);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMaxMessageSizeExceedsUInt64_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=max-message-size:100000", "a=max-message-size:18446744073709551616", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out _);

    Assert.False(parsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMaxMessageSizeHasLeadingZero_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=max-message-size:100000", "a=max-message-size:00100000", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("max-message-size", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMaxMessageSizeZero_KeepsZeroForUnlimited()
  {
    var sdp = Rfc8841Offer.Replace("a=max-message-size:100000", "a=max-message-size:0", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal(0ul, model.MaxMessageSize);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMediaAttributeOverridesSession_ValueFromMediaWins()
  {
    var sdp = Rfc8841Offer + "\r\na=ice-ufrag:Z9kQ";

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("Z9kQ", model.IceUfrag);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMediaDefinesOwnFingerprints_SessionScopeIgnored_ReturnsFalse()
  {
    var sdp = Rfc8841Offer
        + "\r\na=fingerprint:sha-1 " + string.Join(':', Enumerable.Repeat("AB", 20))
        + "\r\na=fingerprint:sha-384 " + string.Join(':', Enumerable.Repeat("AB", 48));

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("sha-256", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMediaFieldsAndAttributeNamesUseMixedCase_Parses()
  {
    var sdp = Rfc8841Offer
        .Replace("UDP/DTLS/SCTP webrtc-datachannel", "UDP/DTLS/SCTP WEBRTC-DATACHANNEL", StringComparison.Ordinal)
        .Replace("a=sctp-port:5000", "a=SCTP-Port:5000", StringComparison.Ordinal)
        .Replace("a=fingerprint:SHA-256", "a=FINGERPRINT:SHA-256", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal((ushort)5000, model.SctpPort);
    Assert.Equal("sha-256", model.Fingerprint.Algorithm);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMidAbsent_ReturnsFalse()
  {
    var sdp = WithoutLine("a=mid");

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("mid", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenMidAtSessionLevel_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("t=0 0", "t=0 0\na=mid:1", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("media-level", error);
  }

  // The group is renamed to the mid so the BUNDLE-mid check does not mask the token check: were the
  // group left naming mid 0, a mid like "0/1" that wrongly passed the token check would still be
  // rejected by the group check (whose error also contains "mid"), leaving the token set unwitnessed.
  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("0 1")]
  [InlineData("0\t1")]
  [InlineData("0/1")]
  [InlineData("0;1")]
  [InlineData("0\"1")]
  [InlineData("0:1")]
  public void Parse_WhenMidIsNotAToken_ReturnsFalse(string mid)
  {
    var sdp = Rfc8841Offer
        .Replace("a=mid:0", $"a=mid:{mid}", StringComparison.Ordinal)
        .Replace("a=group:BUNDLE 0", $"a=group:BUNDLE {mid}", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("mid", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenNoDataSection_ReturnsFalse()
  {
    var parsed = SdpParser.TryParse("v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n", RTCSdpType.Offer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  // RFC 8842 section 5.3 requires the answerer to accept offers with other a=setup values, so
  // the actpass requirement from RFC 9429 section 5.2.1 is a generation rule, not a receive rule.
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenOfferCarriesActiveRole_Succeeds()
  {
    var sdp = Rfc8841Offer.Replace("a=setup:actpass", "a=setup:active", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal(SdpSetupRole.Active, model.Setup);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("o=- x y IN IP4 127.0.0.1")]
  [InlineData("o=- 1234567890 x IN IP4 127.0.0.1")]
  [InlineData("o=- 1x 1 IN IP4 127.0.0.1")]
  [InlineData("o=- 1234567890 1 IN IP4 127.0.0.1 extra")]
  public void Parse_WhenOriginLineMalformed_ReturnsFalse(string origin)
  {
    var sdp = Rfc8841Offer.Replace("o=- 1234567890 1 IN IP4 127.0.0.1", origin, StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("o=", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenOriginSessionIdExceedsSignedSixtyFourBitRange_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("o=- 1234567890 1 IN IP4 127.0.0.1", "o=- 99999999999999999999999 1 IN IP4 127.0.0.1", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("o=", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenOriginSessionIdHasLeadingZero_ParsesCanonicalized()
  {
    var sdp = Rfc8841Offer.Replace("o=- 1234567890 1 IN IP4 127.0.0.1", "o=- 01234567890 0001 IN IP4 127.0.0.1", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("1234567890", model.OriginSessionId);
    Assert.Equal(1ul, model.OriginSessionVersion);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenOriginSessionVersionExceedsUInt32_Parses()
  {
    var sdp = Rfc8841Offer.Replace("o=- 1234567890 1 IN IP4 127.0.0.1", "o=- 1234567890 4294967296 IN IP4 127.0.0.1", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal(4294967296ul, model.OriginSessionVersion);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenOriginSessionVersionNotDigits_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("o=- 1234567890 1 IN IP4 127.0.0.1", "o=- 1234567890 abc IN IP4 127.0.0.1", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out _);

    Assert.False(parsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenOriginSessionVersionUnrepresentable_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("o=- 1234567890 1 IN IP4 127.0.0.1", "o=- 1234567890 18446744073709551616 IN IP4 127.0.0.1", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out _);

    Assert.False(parsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenPrAnswerCarriesActpass_ReturnsFalse()
  {
    var parsed = SdpParser.TryParse(Rfc8841Offer, RTCSdpType.PrAnswer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenRejectedMediaSectionPresent_IgnoresIt()
  {
    var sdp = Rfc8841Offer + "\r\nm=audio 0 UDP/TLS/RTP/SAVPF 0";

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("0", model.Mid);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenRollbackType_ReturnsFalse()
  {
    var parsed = SdpParser.TryParse(Rfc8841Offer, RTCSdpType.Rollback, out _, out _);

    Assert.False(parsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSctpPortAbsent_ReturnsFalseWithRfcReason()
  {
    var sdp = WithoutLine("a=sctp-port");

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("8841", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSctpPortAtSessionLevel_ReturnsFalse()
  {
    var sdp = WithoutLine("a=sctp-port").Replace("t=0 0", "t=0 0\na=sctp-port:5000", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("media-level", error);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("05000")]
  [InlineData("0000500")]
  public void Parse_WhenSctpPortHasLeadingZero_ReturnsFalse(string value)
  {
    var sdp = Rfc8841Offer.Replace("a=sctp-port:5000", "a=sctp-port:" + value, StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("sctp-port", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSctpPortIsZero_ParsesWithZeroForM4ToInterpret()
  {
    var sdp = Rfc8841Offer.Replace("a=sctp-port:5000", "a=sctp-port:0", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal((ushort)0, model.SctpPort);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSdpIsNull_ReturnsFalse()
  {
    var parsed = SdpParser.TryParse(null, RTCSdpType.Offer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSecondDataSectionPresent_ReturnsFalse()
  {
    var sdp = Rfc8841Offer + "\r\nm=application 54112 UDP/DTLS/SCTP webrtc-datachannel";

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out _);

    Assert.False(parsed);
    Assert.Null(model);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSessionAttributeDuplicated_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace(
        "a=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT2",
        "a=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT2\na=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT3",
        StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("Duplicate", error);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("v=0")]
  [InlineData("o=-")]
  [InlineData("s=-")]
  [InlineData("t=0 0")]
  public void Parse_WhenSessionLineDuplicated_ReturnsFalse(string prefix)
  {
    var line = Rfc8841Offer.Split('\n').First(l => l.StartsWith(prefix, StringComparison.Ordinal));
    var sdp = Rfc8841Offer.Replace(line, line + "\n" + line, StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("Duplicate", error);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("v=0")]
  [InlineData("o=-")]
  [InlineData("s=-")]
  [InlineData("t=0 0")]
  public void Parse_WhenSessionLineMissing_ReturnsFalse(string prefix)
  {
    var sdp = WithoutLine(prefix);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out var model, out var error);

    Assert.False(parsed);
    Assert.Null(model);
    Assert.Contains("session line", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSessionNameEmpty_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("s=-", "s=", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("s=", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSetupInvalidValue_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=setup:actpass", "a=setup:holdconn", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("holdconn", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenSetupMissing_ReturnsFalse()
  {
    var sdp = WithoutLine("a=setup");

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("a=setup", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenTimingLineInvalid_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("t=0 0", "t=garbage", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("t=", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenTlsIdAbsent_ParsesWithNullTlsId()
  {
    var model = SdpParser.Parse(WithoutLine("a=tls-id"), RTCSdpType.Offer);

    Assert.Null(model.TlsId);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenTlsIdAtSessionLevel_ParsesWithTlsId()
  {
    var sdp = WithoutLine("a=tls-id").Replace("t=0 0", "t=0 0\na=tls-id:abc3de65cddef001be82", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("abc3de65cddef001be82", model.TlsId);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenTlsIdInBothScopes_MediaWins()
  {
    var sdp = Rfc8841Offer.Replace("t=0 0", "t=0 0\na=tls-id:0123456789abcdefghij", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("abc3de65cddef001be82", model.TlsId);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("short")]
  [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!")]
  [InlineData("abc3de65cddef001be8")]
  public void Parse_WhenTlsIdMalformed_ReturnsFalse(string tlsId)
  {
    var sdp = Rfc8841Offer.Replace("a=tls-id:abc3de65cddef001be82", "a=tls-id:" + tlsId, StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("tls-id", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenTrickleCandidateLinesEmbedded_Parses()
  {
    var sdp = Rfc8841Offer
        + "\r\na=candidate:1 1 udp 2113929471 203.0.113.200 10200 typ host"
        + "\r\na=candidate:2 1 udp 1845494015 198.51.100.200 11200 typ srflx raddr 203.0.113.200 rport 10200";

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("0", model.Mid);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenUfragContainsIceCharSymbols_Parses()
  {
    var sdp = Rfc8841Offer.Replace("a=ice-ufrag:7sFv", "a=ice-ufrag:aB+/dEF", StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal("aB+/dEF", model.IceUfrag);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenUfragExceedsTwoHundredFiftySixChars_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=ice-ufrag:7sFv", "a=ice-ufrag:" + new string('A', 257), StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("ice-ufrag", error);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenUfragIsTwoHundredFiftySixChars_Parses()
  {
    var ufrag = new string('A', 256);
    var sdp = Rfc8841Offer.Replace("a=ice-ufrag:7sFv", "a=ice-ufrag:" + ufrag, StringComparison.Ordinal);

    var model = SdpParser.Parse(sdp, RTCSdpType.Offer);

    Assert.Equal(ufrag, model.IceUfrag);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Parse_WhenUfragMalformed_ReturnsFalse()
  {
    var sdp = Rfc8841Offer.Replace("a=ice-ufrag:7sFv", "a=ice-ufrag:ab!", StringComparison.Ordinal);

    var parsed = SdpParser.TryParse(sdp, RTCSdpType.Offer, out _, out var error);

    Assert.False(parsed);
    Assert.Contains("ice-ufrag", error);
  }

  private static string WithoutLine(string prefix)
  {
    var kept = new List<string>();
    var removedPrevious = false;
    foreach (var line in Rfc8841Offer.Split('\n'))
    {
      if (line.StartsWith(prefix, StringComparison.Ordinal))
      {
        removedPrevious = true;
        continue;
      }

      if (removedPrevious && line.StartsWith(' '))
      {
        removedPrevious = false;
        continue;
      }

      removedPrevious = false;
      kept.Add(line);
    }

    return string.Join('\n', kept);
  }
}
