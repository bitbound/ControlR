using System.Globalization;

namespace ControlR.WebRtc.Sdp;

// The negotiated state of the single data m-section. Runtime flags such as fingerprint
// verification live on the connection, not on the negotiated model.
public sealed record DataSessionSdp
{
    public const uint DefaultMaxMessageSize = 65536;

    public required string Mid { get; init; }
    public required ushort SctpPort { get; init; }
    public required string IceUfrag { get; init; }
    public required string IcePwd { get; init; }
    public required SdpFingerprint Fingerprint { get; init; }
    public required SdpSetupRole Setup { get; init; }

    // RFC 8841 section 6 defines the 64K default, so an absent attribute is stored as that value.
    // A zero value means any size subject to memory.
    public uint MaxMessageSize { get; init; } = DefaultMaxMessageSize;
    public string OriginSessionId { get; init; } = Random.Shared.NextInt64(1, long.MaxValue).ToString(CultureInfo.InvariantCulture);
    public uint OriginSessionVersion { get; init; }
}
