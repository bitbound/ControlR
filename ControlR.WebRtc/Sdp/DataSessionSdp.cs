using System.Globalization;
using System.Security.Cryptography;

namespace ControlR.WebRtc.Sdp;

// The negotiated state of the single data m-section. Runtime flags such as fingerprint
// verification live on the connection, not on the negotiated model.
public sealed record DataSessionSdp
{
  public const ulong DefaultMaxMessageSize = 65536;

  public required string Mid { get; init; }
  public required ushort SctpPort { get; init; }
  public required string IceUfrag { get; init; }
  public required string IcePwd { get; init; }
  public required SdpFingerprint Fingerprint { get; init; }
  public required SdpSetupRole Setup { get; init; }

  // RFC 8841 section 6 defines the 64K default, so an absent attribute is stored as that value.
  // A zero value means any size subject to memory.
  public ulong MaxMessageSize { get; init; } = DefaultMaxMessageSize;

  // RFC 9429 section 5.2.1 recommends 63 cryptographically random bits for the sess-id.
  public string OriginSessionId { get; init; } = GenerateOriginSessionId();

  public ulong OriginSessionVersion { get; init; }

  // Receive state only; RFC 9429 section 5.2.1 forbids generating a=ice-lite.
  public bool IceLite { get; init; }

  // Offerers set the RFC 9429 section 5.2.1 set, typically trickle and ice2. The default is null
  // because an answerer may list only options the offer carried (section 5.3.1), so a hand-built
  // answer must not imply trickling that the peer never offered.
  public IReadOnlyList<string>? IceOptions { get; init; }

  // An offerer must set one before serializing (RFC 9429 section 5.2.1). An answerer leaves it
  // null when the offer omitted it, per the RFC 8842 section 5.3 MUST NOT.
  public string? TlsId { get; init; }

  // RFC 8842 section 4 demands at least 120 bits of randomness. Eighteen bytes in base64 carry
  // 144 bits, divide evenly so no '=' padding appears, and stay inside the tls-id character set.
  public static string GenerateTlsId() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

  // Sequence comparison for IceOptions; the record default would compare list references.
  public bool Equals(DataSessionSdp? other)
  {
    return other is not null
        && Mid == other.Mid
        && SctpPort == other.SctpPort
        && IceUfrag == other.IceUfrag
        && IcePwd == other.IcePwd
        && Fingerprint == other.Fingerprint
        && Setup == other.Setup
        && MaxMessageSize == other.MaxMessageSize
        && OriginSessionId == other.OriginSessionId
        && OriginSessionVersion == other.OriginSessionVersion
        && IceLite == other.IceLite
        && (IceOptions is null
            ? other.IceOptions is null
            : other.IceOptions is not null && IceOptions.SequenceEqual(other.IceOptions))
        && TlsId == other.TlsId;
  }

  public override int GetHashCode()
  {
    var hash = new HashCode();
    hash.Add(Mid, StringComparer.Ordinal);
    hash.Add(SctpPort);
    hash.Add(IceUfrag, StringComparer.Ordinal);
    hash.Add(IcePwd, StringComparer.Ordinal);
    hash.Add(Fingerprint);
    hash.Add(Setup);
    hash.Add(MaxMessageSize);
    hash.Add(OriginSessionId, StringComparer.Ordinal);
    hash.Add(OriginSessionVersion);
    hash.Add(IceLite);
    if (IceOptions is not null)
    {
      foreach (var tag in IceOptions)
      {
        hash.Add(tag, StringComparer.Ordinal);
      }
    }

    hash.Add(TlsId, StringComparer.Ordinal);
    return hash.ToHashCode();
  }

  // The record default ToString would print IcePwd in any log or exception that stringifies the model.
  public override string ToString() => "[REDACTED]";

  // The mask yields 63 random bits per RFC 9429 section 5.2.1. long.MaxValue itself is resampled
  // because the sess-id is compared exclusive against that bound on parse and serialize.
  public static string GenerateOriginSessionId()
  {
    long value;
    do
    {
      value = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8)) & long.MaxValue;
    }
    while (value == long.MaxValue);

    return value.ToString(CultureInfo.InvariantCulture);
  }
}
