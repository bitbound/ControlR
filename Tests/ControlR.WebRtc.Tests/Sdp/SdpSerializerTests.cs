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
    };

    [Fact]
    public void Serialize_AnswerWithActiveRole_EmitsActiveSetup()
    {
        var sdp = SdpSerializer.Serialize(_model with { Setup = SdpSetupRole.Active });

        Assert.Contains("a=setup:active", sdp);
    }

    [Fact]
    public void Serialize_Offer_EmitsDataOnlyConstants()
    {
        var sdp = SdpSerializer.Serialize(_model);

        var lines = sdp.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("v=0", lines[0]);
        Assert.Contains("m=application 9 UDP/DTLS/SCTP webrtc-datachannel", lines);
        Assert.Contains("a=group:BUNDLE 0", lines);
        Assert.Contains("a=setup:actpass", lines);
        Assert.Contains("a=max-message-size:65536", lines);
        Assert.Contains("a=fingerprint:sha-256 12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD:B9:B1:3F:82:18:3B:54:02:12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD", lines);
    }

    [Fact]
    public void Serialize_Offer_PlacesBundleBeforeAndAttributesAfterTheMediaLine()
    {
        var lines = SdpSerializer.Serialize(_model).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var mediaIndex = Array.FindIndex(lines, static line => line.StartsWith("m=application", StringComparison.Ordinal));

        var bundleIndex = Array.FindIndex(lines, static line => line.StartsWith("a=group:BUNDLE", StringComparison.Ordinal));
        Assert.True(bundleIndex >= 0 && bundleIndex < mediaIndex, "The BUNDLE group must be session-level, before the m= line.");

        foreach (var attribute in new[] { "a=mid:", "a=sctp-port:", "a=max-message-size:", "a=ice-ufrag:", "a=ice-pwd:", "a=fingerprint:", "a=setup:" })
        {
            var index = Array.FindIndex(lines, line => line.StartsWith(attribute, StringComparison.Ordinal));
            Assert.True(index > mediaIndex, $"{attribute} must follow the m= line.");
        }
    }

    [Fact]
    public void Serialize_WhenIcePwdContainsLineBreak_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { IcePwd = "dOTZKZNVlO9RSGsEGM63JXT2\r\na=setup:active" }));
    }

    [Fact]
    public void Serialize_WhenIceUfragTooShort_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { IceUfrag = "ab1" }));
    }

    [Fact]
    public void Serialize_WhenMidContainsLineBreak_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Mid = "0\r\na=setup:active" }));
    }

    [Fact]
    public void Serialize_WhenMidContainsSpace_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Mid = "0 1" }));
    }

    [Fact]
    public void Serialize_WhenMidIsBlank_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { Mid = " " }));
    }

    [Fact]
    public void Serialize_WhenOriginSessionIdContainsSpace_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => SdpSerializer.Serialize(_model with { OriginSessionId = "1234567890 evil" }));
    }

    [Fact]
    public void Serialize_WithExplicitMaxMessageSize_EmitsValue()
    {
        var sdp = SdpSerializer.Serialize(_model with { MaxMessageSize = 262144 });

        Assert.Contains("a=max-message-size:262144", sdp);
    }

    [Fact]
    public void Serialize_WithMaxMessageSizeZero_EmitsZeroForUnlimited()
    {
        var sdp = SdpSerializer.Serialize(_model with { MaxMessageSize = 0 });

        Assert.Contains("a=max-message-size:0", sdp);
    }
}
