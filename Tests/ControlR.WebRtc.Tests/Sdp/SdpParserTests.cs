using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Tests.Sdp;

public class SdpParserTests
{
    // Shape derived from the RFC 8841 section 13.1 offer example. RFC 8839 section 5.4 and the
    // RFC 9429 examples place the ICE credentials and fingerprint at session level, which is
    // where browsers put them.
    private const string Rfc8841Offer = """
        v=0
        o=- 1234567890 1 IN IP4 127.0.0.1
        s=-
        t=0 0
        a=ice-ufrag:7sFv
        a=ice-pwd:dOTZKZNVlO9RSGsEGM63JXT2
        a=group:BUNDLE 0
        m=application 54111 UDP/DTLS/SCTP webrtc-datachannel
        c=IN IP6 2001:DB8::A8FD
        a=mid:0
        a=tls-id:abc3de65cddef001be82
        a=setup:actpass
        a=fingerprint:SHA-256 12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD:B9:B1:3F:82:18:3B:54:02:12:DF:
         3E:5D:49:6B:19:E5:7C:AB:4A:AD
        a=sctp-port:5000
        a=max-message-size:100000
        """;

    [Fact]
    public void ParseSerializeRoundTrip_PreservesAllFields()
    {
        var parsed = SdpParser.Parse(Rfc8841Offer);

        var reparsed = SdpParser.Parse(SdpSerializer.Serialize(parsed));

        Assert.Equal(parsed.Mid, reparsed.Mid);
        Assert.Equal(parsed.SctpPort, reparsed.SctpPort);
        Assert.Equal(parsed.MaxMessageSize, reparsed.MaxMessageSize);
        Assert.Equal(parsed.IceUfrag, reparsed.IceUfrag);
        Assert.Equal(parsed.IcePwd, reparsed.IcePwd);
        Assert.Equal(parsed.Setup, reparsed.Setup);
        Assert.Equal(parsed.Fingerprint.Algorithm, reparsed.Fingerprint.Algorithm);
        Assert.Equal(parsed.Fingerprint.Digest, reparsed.Fingerprint.Digest);
    }

    [Fact]
    public void Parse_Rfc8841Offer_ExtractsAllFields()
    {
        var model = SdpParser.Parse(Rfc8841Offer);

        Assert.Equal("0", model.Mid);
        Assert.Equal((ushort)5000, model.SctpPort);
        Assert.Equal(100000u, model.MaxMessageSize);
        Assert.Equal("7sFv", model.IceUfrag);
        Assert.Equal("dOTZKZNVlO9RSGsEGM63JXT2", model.IcePwd);
        Assert.Equal(SdpSetupRole.Actpass, model.Setup);
        Assert.Equal("sha-256", model.Fingerprint.Algorithm);
        Assert.Equal(32, model.Fingerprint.Digest.Length);
        Assert.Equal(0x12, model.Fingerprint.Digest[0]);
        Assert.Equal(0xDF, model.Fingerprint.Digest[1]);
        Assert.Equal(0x4A, model.Fingerprint.Digest[^2]);
        Assert.Equal(0xAD, model.Fingerprint.Digest[^1]);
    }

    [Fact]
    public void Parse_WhenAudioSectionPresent_ReturnsFalse()
    {
        var sdp = Rfc8841Offer + "\r\nm=audio 9 UDP/TLS/RTP/SAVPF 96";

        var parsed = SdpParser.TryParse(sdp, out var model, out var error);

        Assert.False(parsed);
        Assert.Null(model);
        Assert.Contains("m=audio", error);
    }

    [Fact]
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
            a=setup:active
            a=sctp-port:5000
            """;

        var model = SdpParser.Parse(sdp);

        Assert.Equal("d1", model.Mid);
        Assert.Equal(SdpSetupRole.Active, model.Setup);
        Assert.Equal(0x7B, model.Fingerprint.Digest[0]);
        Assert.Null(model.MaxMessageSize);
    }

    [Theory]
    [InlineData("crypto")]
    [InlineData("key-mgmt")]
    [InlineData("ice-lite")]
    public void Parse_WhenJsepForbiddenAttributePresent_ReturnsFalse(string attribute)
    {
        var sdp = Rfc8841Offer + "\r\na=" + attribute + ":1 FIPS-HMAC-SHA1_80:0x000000000000000000000000";

        var parsed = SdpParser.TryParse(sdp, out var model, out var error);

        Assert.False(parsed);
        Assert.Null(model);
        Assert.Contains(attribute, error);
    }

    [Fact]
    public void Parse_WhenMaxMessageSizeAbsent_IsNullForSixtyFourKDefault()
    {
        var sdp = WithoutLine("a=max-message-size");

        var model = SdpParser.Parse(sdp);

        Assert.Null(model.MaxMessageSize);
    }

    [Fact]
    public void Parse_WhenNoDataSection_ReturnsFalse()
    {
        var parsed = SdpParser.TryParse("v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n", out var model, out _);

        Assert.False(parsed);
        Assert.Null(model);
    }

    [Fact]
    public void Parse_WhenRejectedMediaSectionPresent_IgnoresIt()
    {
        var sdp = Rfc8841Offer + "\r\nm=audio 0 UDP/TLS/RTP/SAVPF 0";

        var model = SdpParser.Parse(sdp);

        Assert.Equal("0", model.Mid);
    }

    [Fact]
    public void Parse_WhenSctpPortAbsent_ReturnsFalseWithRfcReason()
    {
        var sdp = WithoutLine("a=sctp-port");

        var parsed = SdpParser.TryParse(sdp, out var model, out var error);

        Assert.False(parsed);
        Assert.Null(model);
        Assert.Contains("8841", error);
    }

    [Fact]
    public void Parse_WhenSecondDataSectionPresent_ReturnsFalse()
    {
        var sdp = Rfc8841Offer + "\r\nm=application 54112 UDP/DTLS/SCTP webrtc-datachannel";

        var parsed = SdpParser.TryParse(sdp, out var model, out _);

        Assert.False(parsed);
        Assert.Null(model);
    }

    [Fact]
    public void Parse_WhenSetupInvalidValue_ReturnsFalse()
    {
        var sdp = Rfc8841Offer.Replace("a=setup:actpass", "a=setup:holdconn", StringComparison.Ordinal);

        var parsed = SdpParser.TryParse(sdp, out _, out var error);

        Assert.False(parsed);
        Assert.Contains("holdconn", error);
    }

    [Fact]
    public void Parse_WhenSetupMissing_ReturnsFalse()
    {
        var sdp = WithoutLine("a=setup");

        var parsed = SdpParser.TryParse(sdp, out _, out var error);

        Assert.False(parsed);
        Assert.Contains("a=setup", error);
    }

    private static string WithoutLine(string prefix)
    {
        return string.Join('\n', Rfc8841Offer.Split('\n').Where(line => !line.StartsWith(prefix, StringComparison.Ordinal)));
    }
}
