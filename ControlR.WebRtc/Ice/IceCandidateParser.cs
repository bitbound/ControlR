using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

namespace ControlR.WebRtc.Ice;

// Parses the a=candidate attribute grammar of RFC 8839 section 5.1. FQDN addresses are rejected
// because the RFC makes an agent processing remote candidates ignore them.
public static class IceCandidateParser
{
  public static bool TryParse(string? candidate, [NotNullWhen(true)] out IceCandidate? parsed, out string? error)
  {
    parsed = null;
    if (string.IsNullOrWhiteSpace(candidate))
    {
      error = "The candidate attribute is empty.";
      return false;
    }

    var text = candidate.Trim();
    if (text.StartsWith("a=", StringComparison.OrdinalIgnoreCase))
    {
      text = text[2..];
    }

    if (text.StartsWith("candidate:", StringComparison.OrdinalIgnoreCase))
    {
      text = text[10..];
    }

    var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (fields.Length < 8)
    {
      error = $"A candidate needs foundation, component, transport, priority, address, port, typ, and type. Found: {candidate}";
      return false;
    }

    if (!IsFoundation(fields[0]))
    {
      error = $"The foundation must be 1 to 32 letters, digits, '+' or '/'. RFC 8839 section 5.1. Found: {fields[0]}";
      return false;
    }

    if (!IsDigits(fields[1], 3) || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var componentId) || componentId != 1)
    {
      error = $"The data channel has the single component 1. RFC 8839 section 5.1. Found: {fields[1]}";
      return false;
    }

    if (!fields[2].Equals("udp", StringComparison.OrdinalIgnoreCase))
    {
      error = $"Only UDP candidates are supported. RFC 8839 section 5.1 defines UDP. Found: {fields[2]}";
      return false;
    }

    if (!IsDigits(fields[3], 10)
        || !uint.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var priority)
        || priority is < 1 or > int.MaxValue)
    {
      error = $"The priority must be 1 to 2147483647. RFC 8839 section 5.1. Found: {fields[3]}";
      return false;
    }

    if (!TryParseAddress(fields[4], out var address))
    {
      error = $"The connection-address must be a literal IPv4 or IPv6 address, not an FQDN. RFC 8839 section 5.1. Found: {fields[4]}";
      return false;
    }

    if (!TryParsePort(fields[5], out var port))
    {
      error = $"The port must be 1 to 65535. RFC 8839 section 5.1. Found: {fields[5]}";
      return false;
    }

    if (!fields[6].Equals("typ", StringComparison.OrdinalIgnoreCase))
    {
      error = $"The type field must be introduced by typ. RFC 8839 section 5.1. Found: {fields[6]}";
      return false;
    }

    if (!TryParseType(fields[7], out var type))
    {
      error = $"The candidate type must be host, srflx, prflx, or relay. RFC 8839 section 5.1. Found: {fields[7]}";
      return false;
    }

    var extensions = new List<string>();
    IPAddress? relatedAddress = null;
    int? relatedPort = null;
    string? usernameFragment = null;
    var index = 8;
    while (index < fields.Length)
    {
      var remaining = fields.Length - index;
      if (fields[index].Equals("raddr", StringComparison.OrdinalIgnoreCase))
      {
        if (relatedAddress is not null || remaining < 2 || !TryParseAddress(fields[index + 1], out relatedAddress))
        {
          error = $"The raddr field is duplicated, missing a value, or not an IP literal. RFC 8839 section 5.1. Found: {candidate}";
          return false;
        }

        index += 2;
      }
      else if (fields[index].Equals("rport", StringComparison.OrdinalIgnoreCase))
      {
        if (relatedPort is not null || remaining < 2 || !TryParseRelatedPort(fields[index + 1], out var related))
        {
          error = $"The rport field is duplicated, missing a value, or out of range. RFC 8839 section 5.1. Found: {candidate}";
          return false;
        }

        relatedPort = related;
        index += 2;
      }
      else
      {
        if (remaining < 2 || !IsToken(fields[index]) || !IsVchar(fields[index + 1]))
        {
          error = $"Every candidate extension is a token name and a printable value. RFC 8839 section 5.1. Found: {candidate}";
          return false;
        }

        // The ufrag extension names the candidate's credential realm, so it is surfaced on the
        // property and also kept in the opaque tail so the line round trips.
        if (fields[index].Equals("ufrag", StringComparison.OrdinalIgnoreCase))
        {
          usernameFragment ??= fields[index + 1];
        }

        extensions.Add(fields[index]);
        extensions.Add(fields[index + 1]);
        index += 2;
      }
    }

    // RFC 8839 section 5.1 requires the related address for the reflexive and relayed types and
    // forbids it for host candidates.
    if (type == IceCandidateType.Host)
    {
      if (relatedAddress is not null || relatedPort is not null)
      {
        error = "A host candidate must not carry raddr or rport. RFC 8839 section 5.1.";
        return false;
      }
    }
    else if (relatedAddress is null || relatedPort is null)
    {
      error = "A reflexive or relayed candidate requires both raddr and rport. RFC 8839 section 5.1.";
      return false;
    }
    else if (relatedAddress.AddressFamily != address.AddressFamily)
    {
      error = "The related address must share the family of the candidate address. RFC 8445 section 5.1.1.3.";
      return false;
    }

    parsed = new IceCandidate
    {
      Foundation = fields[0],
      Priority = priority,
      Address = address,
      Port = port,
      Type = type,
      RelatedAddress = relatedAddress,
      RelatedPort = relatedPort,
      UsernameFragment = usernameFragment,
      Extensions = string.Join(' ', extensions),
    };
    error = null;
    return true;
  }

  // The DIGIT productions of RFC 8839 section 5.1 admit leading zeros, so the value bound is
  // the parse, not the digit count.
  private static bool IsDigits(string text, int maxDigits)
  {
    return text.Length is >= 1 && text.Length <= maxDigits && text.All(char.IsAsciiDigit);
  }

  // ice-char of RFC 8839 section 5.1.
  private static bool IsFoundation(string text)
  {
    return text.Length is >= 1 and <= 32 && text.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');
  }

  // The RFC 4566 token character set, which bounds an extension name.
  private static bool IsToken(string text)
  {
    return text.Length > 0 && text.All(static c => c is '!'
        or >= '#' and <= '\''
        or >= '*' and <= '+'
        or >= '-' and <= '.'
        or >= '0' and <= '9'
        or >= 'A' and <= 'Z'
        or >= '^' and <= '~');
  }

  // extension-att-value of RFC 8839 section 5.1 is *VCHAR, printable ASCII without space.
  private static bool IsVchar(string text)
  {
    return text.Length > 0 && text.All(static c => c is >= '\u0021' and <= '\u007E');
  }

  // The grammar distinguishes the families by the presence of a colon, and the RFC makes an
  // agent ignore FQDNs, so anything that is not a literal is rejected.
  private static bool TryParseAddress(string text, [NotNullWhen(true)] out IPAddress? address)
  {
    address = null;
    if (text.Contains('%'))
    {
      return false;
    }

    var expectsIPv6 = text.Contains(':');
    if (!IPAddress.TryParse(text, out var parsedAddress))
    {
      return false;
    }

    var isIPv6 = parsedAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
    if (expectsIPv6 != isIPv6)
    {
      return false;
    }

    address = parsedAddress;
    return true;
  }

  private static bool TryParsePort(string text, out int port)
  {
    port = 0;
    if (!IsDigits(text, 5) || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
    {
      return false;
    }

    if (value is < 1 or > 65535)
    {
      return false;
    }

    port = value;
    return true;
  }

  // The rel-port production of RFC 8839 section 5.1 borrows the RFC 4566 port grammar, a bare
  // 1*5DIGIT that admits zero, and libwebrtc sends "rport 0" on every server-reflexive candidate.
  private static bool TryParseRelatedPort(string text, out int port)
  {
    port = 0;
    if (!IsDigits(text, 5) || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > 65535)
    {
      return false;
    }

    port = value;
    return true;
  }

  private static bool TryParseType(string text, out IceCandidateType type)
  {
    switch (text.ToLowerInvariant())
    {
      case "host":
        type = IceCandidateType.Host;
        return true;
      case "srflx":
        type = IceCandidateType.ServerReflexive;
        return true;
      case "prflx":
        type = IceCandidateType.PeerReflexive;
        return true;
      case "relay":
        type = IceCandidateType.Relay;
        return true;
      default:
        type = IceCandidateType.Host;
        return false;
    }
  }
}
