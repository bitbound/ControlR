namespace ControlR.WebRtc.Sdp;

public sealed record SdpFingerprint(string Algorithm, byte[] Digest)
{
    public string HexDigest => string.Join(':', Convert.ToHexString(Digest).Chunk(2).Select(static pair => new string(pair)));

    public override string ToString() => $"{Algorithm} {HexDigest}";
}
