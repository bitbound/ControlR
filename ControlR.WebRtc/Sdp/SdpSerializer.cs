using System.Text;

namespace ControlR.WebRtc.Sdp;

public static class SdpSerializer
{
    public const string Format = "webrtc-datachannel";
    public const string Proto = "UDP/DTLS/SCTP";

    // Port 9 is the IANA discard port. Browsers put it in the m= line of a bundled data section.
    public const int RoutedPort = 9;

    public static string Serialize(DataSessionSdp model)
    {
        ThrowIfNotSerializable(model.Mid, nameof(model.Mid));
        ThrowIfNotSerializable(model.OriginSessionId, nameof(model.OriginSessionId));
        if (!IsIceUfrag(model.IceUfrag))
        {
            throw new ArgumentException("a=ice-ufrag must be 4 to 256 characters of letters, digits, '+' or '/'. RFC 8839 section 5.4.", nameof(model.IceUfrag));
        }

        if (!IsIcePwd(model.IcePwd))
        {
            throw new ArgumentException("a=ice-pwd must be 22 to 256 characters of letters, digits, '+' or '/'. RFC 8839 section 5.4.", nameof(model.IcePwd));
        }

        var builder = new StringBuilder();
        builder.Append("v=0\r\n");
        builder.Append($"o=- {model.OriginSessionId} {model.OriginSessionVersion} IN IP4 127.0.0.1\r\n");
        builder.Append("s=-\r\n");
        builder.Append("t=0 0\r\n");
        builder.Append($"a=group:BUNDLE {model.Mid}\r\n");
        builder.Append($"m=application {RoutedPort} {Proto} {Format}\r\n");
        builder.Append("c=IN IP4 0.0.0.0\r\n");
        builder.Append($"a=mid:{model.Mid}\r\n");
        builder.Append($"a=sctp-port:{model.SctpPort}\r\n");
        builder.Append($"a=max-message-size:{model.MaxMessageSize}\r\n");
        builder.Append($"a=ice-ufrag:{model.IceUfrag}\r\n");
        builder.Append($"a=ice-pwd:{model.IcePwd}\r\n");
        builder.Append($"a=fingerprint:{model.Fingerprint}\r\n");
        builder.Append($"a=setup:{SetupToString(model.Setup)}\r\n");
        return builder.ToString();
    }

    private static bool IsIcePwd(string value) => value.Length is >= 22 and <= 256 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');

    private static bool IsIceUfrag(string value) => value.Length is >= 4 and <= 256 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');

    private static string SetupToString(SdpSetupRole role) => role switch
    {
        SdpSetupRole.Actpass => "actpass",
        SdpSetupRole.Active => "active",
        SdpSetupRole.Passive => "passive",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown setup role."),
    };

    private static void ThrowIfNotSerializable(string? value, string paramName)
    {
        if (string.IsNullOrEmpty(value) || value.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("The value cannot be written into an SDP line.", paramName);
        }
    }
}
