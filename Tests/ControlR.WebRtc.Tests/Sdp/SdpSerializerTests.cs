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
        var sdp = SdpSerializer.Serialize(_model with { Setup = SdpSetupRole.Actpass });

        var lines = sdp.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("v=0", lines[0]);
        Assert.Contains("m=application 9 UDP/DTLS/SCTP webrtc-datachannel", lines);
        Assert.Contains("a=group:BUNDLE 0", lines);
        Assert.Contains("a=setup:actpass", lines);
        Assert.Contains("a=max-message-size:65536", lines);
        Assert.Contains("a=fingerprint:sha-256 12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD:B9:B1:3F:82:18:3B:54:02:12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD", lines);
    }

    [Fact]
    public void Serialize_WithExplicitMaxMessageSize_EmitsValue()
    {
        var sdp = SdpSerializer.Serialize(_model with { MaxMessageSize = 262144 });

        Assert.Contains("a=max-message-size:262144", sdp);
    }
}
