using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Tests.Sdp;

public class SdpSerializerTests
{
  private static readonly DataSessionSdp _model = new()
  {
    Mid = "0",
    SctpPort = 5000,
    IceUfrag = "7sFv",
    IcePwd = "dOTZKZNVlO9RSGsEGM63JXT2",
    Fingerprint = new SdpFingerprint("sha-256", Convert.FromHexString("12DF3E5D496B19E57CAB4AADB9B13F82183B540212DF3E5D496B19E57CAB4AAD")),
    Setup = SdpSetupRole.Actpass,
    OriginSessionId = "1234567890",
    OriginSessionVersion = 1,
    IceOptions = ["trickle", "ice2"],
    TlsId = "abc3de65cddef001be82",
  };

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_AnswerWithActiveRole_EmitsActiveSetup()
  {
    var sdp = SdpSerializer.Serialize(_model with { Setup = SdpSetupRole.Active });

    Assert.Contains("a=setup:active", sdp);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_EmitsSessionLevelIceOptions()
  {
    var lines = SdpSerializer.Serialize(_model).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    var mediaIndex = Array.FindIndex(lines, static line => line.StartsWith("m=application", StringComparison.Ordinal));
    var optionsIndex = Array.FindIndex(lines, static line => line == "a=ice-options:trickle ice2");

    Assert.True(optionsIndex >= 0 && optionsIndex < mediaIndex, "a=ice-options must be session-level, before the m= line. RFC 9429 section 5.2.1.");
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_NeverEmitsIceLite()
  {
    var sdp = SdpSerializer.Serialize(_model with { IceLite = true });

    Assert.DoesNotContain("a=ice-lite", sdp);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_Offer_EmitsDataOnlyConstants()
  {
    var sdp = SdpSerializer.Serialize(_model);

    var lines = sdp.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    Assert.Equal("v=0", lines[0]);
    Assert.Contains("m=application 9 UDP/DTLS/SCTP webrtc-datachannel", lines);
    Assert.Contains("a=group:BUNDLE 0", lines);
    Assert.Contains("a=setup:actpass", lines);
    Assert.Contains("a=max-message-size:65536", lines);
    Assert.Contains("a=ice-options:trickle ice2", lines);
    Assert.Contains("a=tls-id:abc3de65cddef001be82", lines);
    Assert.Contains("a=fingerprint:sha-256 12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD:B9:B1:3F:82:18:3B:54:02:12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD", lines);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_Offer_PlacesBundleBeforeAndAttributesAfterTheMediaLine()
  {
    var lines = SdpSerializer.Serialize(_model).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    var mediaIndex = Array.FindIndex(lines, static line => line.StartsWith("m=application", StringComparison.Ordinal));

    var bundleIndex = Array.FindIndex(lines, static line => line.StartsWith("a=group:BUNDLE", StringComparison.Ordinal));
    Assert.True(bundleIndex >= 0 && bundleIndex < mediaIndex, "The BUNDLE group must be session-level, before the m= line.");

    foreach (var attribute in new[] { "a=mid:", "a=sctp-port:", "a=max-message-size:", "a=ice-ufrag:", "a=ice-pwd:", "a=fingerprint:", "a=setup:", "a=tls-id:" })
    {
      var index = Array.FindIndex(lines, line => line.StartsWith(attribute, StringComparison.Ordinal));
      Assert.True(index > mediaIndex, $"{attribute} must follow the m= line.");
    }
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenFingerprintNotSha256_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Fingerprint = new SdpFingerprint("sha-384", new byte[48]) }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceOptionsEmpty_ThrowsArgumentException()
  {
    var ex = Assert.Throws<ArgumentException>(() => SdpSerializer.Serialize(_model with { IceOptions = [] }));

    Assert.Contains("null", ex.Message, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceOptionsHasBlankTag_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { IceOptions = ["trickle", ""] }));
  }

  // A hand-built answer that never touches IceOptions must not advertise trickling (RFC 9429 section
  // 5.3.1 allows the line only when the offer carried it), so the default has to be null.
  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceOptionsLeftAtDefault_OmitsIceOptions()
  {
    var answer = new DataSessionSdp
    {
      Mid = "0",
      SctpPort = 5000,
      IceUfrag = "7sFv",
      IcePwd = "dOTZKZNVlO9RSGsEGM63JXT2",
      Fingerprint = new SdpFingerprint("sha-256", Convert.FromHexString("12DF3E5D496B19E57CAB4AADB9B13F82183B540212DF3E5D496B19E57CAB4AAD")),
      Setup = SdpSetupRole.Active,
    };

    var sdp = SdpSerializer.Serialize(answer);

    Assert.DoesNotContain("a=ice-options", sdp);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceOptionsNull_OmitsIceOptions()
  {
    var sdp = SdpSerializer.Serialize(_model with { IceOptions = null });

    Assert.DoesNotContain("a=ice-options", sdp);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceOptionsTagNotLowerCase_ThrowsArgumentException()
  {
    var ex = Assert.Throws<ArgumentException>(() => SdpSerializer.Serialize(_model with { IceOptions = ["Trickle", "ice2"] }));

    Assert.Contains("lower-case", ex.Message, StringComparison.Ordinal);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIcePwdContainsLineBreak_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { IcePwd = "dOTZKZNVlO9RSGsEGM63JXT2\r\na=setup:active" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceUfragExceedsThirtyTwoChars_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { IceUfrag = new string('A', 33) }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenIceUfragTooShort_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { IceUfrag = "ab1" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenMidContainsLineBreak_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Mid = "0\r\na=setup:active" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenMidContainsSpace_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Mid = "0 1" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenMidIsBlank_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Mid = " " }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenModelNull_ThrowsArgumentNullException()
  {
#pragma warning disable CS8625 // Testing the runtime guard for a null argument.
    Assert.Throws<ArgumentNullException>(() => SdpSerializer.Serialize(null));
#pragma warning restore CS8625
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenOriginSessionIdContainsSpace_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { OriginSessionId = "1234567890 evil" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenOriginSessionIdGenerated_SurvivesRoundTrip()
  {
    var model = new DataSessionSdp
    {
      Mid = "0",
      SctpPort = 5000,
      IceUfrag = "7sFv",
      IcePwd = "dOTZKZNVlO9RSGsEGM63JXT2",
      Fingerprint = new SdpFingerprint("sha-256", Convert.FromHexString("12DF3E5D496B19E57CAB4AADB9B13F82183B540212DF3E5D496B19E57CAB4AAD")),
      Setup = SdpSetupRole.Actpass,
    };

    var reparsed = SdpParser.Parse(SdpSerializer.Serialize(model), RTCSdpType.Offer);

    Assert.Equal(model, reparsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenOriginSessionIdHasLeadingZero_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { OriginSessionId = "0123" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenOriginSessionIdIsInt64Max_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(() => SdpSerializer.Serialize(_model with { OriginSessionId = "9223372036854775807" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenOriginSessionIdNotDigits_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { OriginSessionId = "abc" }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenTlsIdGenerated_SurvivesRoundTrip()
  {
    var reparsed = SdpParser.Parse(SdpSerializer.Serialize(_model with { TlsId = DataSessionSdp.GenerateTlsId() }), RTCSdpType.Offer);

    Assert.NotNull(reparsed.TlsId);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("short")]
  [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!")]
  public void Serialize_WhenTlsIdMalformed_ThrowsArgumentException(string tlsId)
  {
    Assert.Throws<ArgumentException>(() => SdpSerializer.Serialize(_model with { TlsId = tlsId }));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WhenTlsIdNull_OmitsTlsId()
  {
    var sdp = SdpSerializer.Serialize(_model with { TlsId = null });

    Assert.DoesNotContain("a=tls-id", sdp);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WithExplicitMaxMessageSize_EmitsValue()
  {
    var sdp = SdpSerializer.Serialize(_model with { MaxMessageSize = 262144 });

    Assert.Contains("a=max-message-size:262144", sdp);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Serialize_WithMaxMessageSizeZero_EmitsZeroForUnlimited()
  {
    var sdp = SdpSerializer.Serialize(_model with { MaxMessageSize = 0 });

    Assert.Contains("a=max-message-size:0", sdp);
  }
}
