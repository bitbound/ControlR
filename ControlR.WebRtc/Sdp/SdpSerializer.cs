using System.Text;

namespace ControlR.WebRtc.Sdp;

public static class SdpSerializer
{
    public const string Format = "webrtc-datachannel";
    public const string Proto = "UDP/DTLS/SCTP";

    // Port 9 is the discard port. RFC 6114 convention for an application section carried over DTLS.
    public const int RoutedPort = 9;

    public static string Serialize(DataSessionSdp model)
    {
        ThrowIfNotSerializable(model.Mid, nameof(model.Mid));
        ThrowIfNotSerializable(model.OriginSessionId, nameof(model.OriginSessionId));
        ThrowIfNotSerializable(model.IceUfrag, nameof(model.IceUfrag));
        ThrowIfNotSerializable(model.IcePwd, nameof(model.IcePwd));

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

    private static string SetupToString(SdpSetupRole role) => role switch
    {
        SdpSetupRole.Actpass => "actpass",
        SdpSetupRole.Active => "active",
        SdpSetupRole.Passive => "passive",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown setup role."),
    };

    private static void ThrowIfNotSerializable(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\r') || value.Contains('\n'))
        {
            throw new ArgumentException("The value cannot be written into an SDP line.", paramName);
        }
    }
}
