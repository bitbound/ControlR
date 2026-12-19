using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ControlR.WebRtc.Ice;

// One ICE candidate as carried by the a=candidate attribute of RFC 8839 section 5.1. The
// Extensions property holds the unparsed trailing name/value pairs; the serializer writes
// raddr and rport before them as the section 5.1 ABNF orders them. Unknown pairs are ignored.
public sealed record IceCandidate
{
  // RFC 8445 section 5.1.2.1 registry values.
  private const byte TypePreferenceHost = 126;
  private const byte TypePreferencePeerReflexive = 110;
  private const byte TypePreferenceServerReflexive = 100;
  private const byte TypePreferenceRelay = 0;

  public required string Foundation { get; init; }
  public required uint Priority { get; init; }
  public required IPAddress Address { get; init; }
  public required int Port { get; init; }
  public required IceCandidateType Type { get; init; }
  public int ComponentId { get; init; } = 1;

  // The RFC 8839 raddr and rport fields, present for the reflexive and relayed types and
  // forbidden for host.
  public IPAddress? RelatedAddress { get; init; }
  public int? RelatedPort { get; init; }

  // W3C RTCIceCandidate.usernameFragment: the ICE ufrag the candidate was received with.
  public string? UsernameFragment { get; init; }

  public string Extensions { get; init; } = string.Empty;

  public IPEndPoint EndPoint => new(Address, Port);

  public IPEndPoint? RelatedEndPoint => RelatedAddress is null
      ? null
      : RelatedPort is null
          ? throw new InvalidOperationException("The related address and the related port must be set together. RFC 8839 section 5.1.")
          : new IPEndPoint(RelatedAddress, RelatedPort.Value);

  // RFC 8445 section 5.1.2.1: type-preference * 2^24 + local-preference * 2^8 +
  // (256 - component-id). The component id range is 1 to 256 per RFC 8839 section 5.1.
  public static uint ComputePriority(IceCandidateType type, ushort localPreference, int componentId)
  {
    if (componentId is < 1 or > 256)
    {
      throw new ArgumentOutOfRangeException(nameof(componentId), "The component id must be 1 to 256. RFC 8839 section 5.1.");
    }

    var typePreference = type switch
    {
      IceCandidateType.Host => TypePreferenceHost,
      IceCandidateType.PeerReflexive => TypePreferencePeerReflexive,
      IceCandidateType.ServerReflexive => TypePreferenceServerReflexive,
      _ => TypePreferenceRelay,
    };

    return ((uint)typePreference << 24) + ((uint)localPreference << 8) + (uint)(256 - componentId);
  }

  // RFC 8445 section 7.1.1: a connectivity check carries the section 5.1.2.1 priority value of
  // the local candidate with the type preference replaced by the peer-reflexive one. The local
  // preference and component fields occupy the low 24 bits, so only the type byte is swapped.
  public uint ComputeCheckPriority()
  {
    return (Priority & 0x00FF_FFFFu) | ((uint)TypePreferencePeerReflexive << 24);
  }

  // RFC 8445 section 5.1.1.3: two candidates share a foundation when they have the same type,
  // the same base, and came from the same STUN server. The transport is always UDP here, so it
  // cannot differentiate. The value itself is arbitrary, so a hash of the inputs is used.
  // Learned peer-reflexive candidates pass a discriminator because section 7.3.1.3 demands a
  // foundation distinct from every other remote candidate.
  public static string ComputeFoundation(IceCandidateType type, IPAddress baseAddress, IPAddress? serverAddress, string? discriminator = null)
  {
    ArgumentNullException.ThrowIfNull(baseAddress);
    var key = $"{(int)type}|{baseAddress}|{serverAddress}{(discriminator is null ? string.Empty : $"|{discriminator}")}";
    return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
  }

  public override string ToString()
  {
    var builder = new StringBuilder();
    builder.Append("candidate:")
        .Append(Foundation).Append(' ')
        .Append(ComponentId).Append(" udp ")
        .Append(Priority.ToString(CultureInfo.InvariantCulture)).Append(' ')
        .Append(Address).Append(' ')
        .Append(Port.ToString(CultureInfo.InvariantCulture))
        .Append(" typ ").Append(ToToken(Type));

    if (Type == IceCandidateType.Host)
    {
      if (RelatedAddress is not null || RelatedPort is not null)
      {
        throw new InvalidOperationException("A host candidate must not carry raddr or rport. RFC 8839 section 5.1.");
      }
    }
    else if (RelatedAddress is null && RelatedPort is null)
    {
      if (Type != IceCandidateType.PeerReflexive)
      {
        throw new InvalidOperationException("A server-reflexive or relayed candidate requires both raddr and rport. RFC 8839 section 5.1.");
      }

      // Section 7.3.1.3 gives the receiver no base for a learned peer-reflexive candidate and
      // section 5.1 requires the fields for it, so the line carries the placeholders the section
      // directs for a withheld base.
      builder.Append(Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? " raddr :: rport 9" : " raddr 0.0.0.0 rport 9");
    }
    else if (RelatedAddress is not null && RelatedPort is not null)
    {
      builder.Append(" raddr ").Append(RelatedAddress)
          .Append(" rport ").Append(RelatedPort.Value.ToString(CultureInfo.InvariantCulture));
    }
    else
    {
      throw new InvalidOperationException("The related address and the related port must be set together. RFC 8839 section 5.1.");
    }

    if (Extensions.Length > 0)
    {
      builder.Append(' ').Append(Extensions);
    }

    return builder.ToString();
  }

  private static string ToToken(IceCandidateType type)
  {
    return type switch
    {
      IceCandidateType.Host => "host",
      IceCandidateType.ServerReflexive => "srflx",
      IceCandidateType.PeerReflexive => "prflx",
      IceCandidateType.Relay => "relay",
      _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
  }
}
