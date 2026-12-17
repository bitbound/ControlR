using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace ControlR.WebRtc.Sdp;

public static class SdpParser
{
  public static DataSessionSdp Parse(string? sdp, RTCSdpType type)
  {
    if (!TryParse(sdp, type, out var model, out var error))
    {
      throw new SdpParseException(error ?? "The SDP is not a valid data-channel session description.");
    }

    return model;
  }

  public static bool TryParse(string? sdp, RTCSdpType type, [NotNullWhen(true)] out DataSessionSdp? model, out string? error)
  {
    model = null;
    if (sdp is null)
    {
      error = "The SDP is null.";
      return false;
    }

    if (type == RTCSdpType.Rollback)
    {
      error = "Rollback carries no session description.";
      return false;
    }

    var sessionAttributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var dataAttributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var sessionFingerprints = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    var dataFingerprints = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    var seenMedia = false;
    var inDataSection = false;
    var dataSections = 0;
    var versionSeen = false;
    string? originSessionId = null;
    var originVersion = 0ul;
    var sessionNameSeen = false;
    var timingSeen = false;

    foreach (var line in UnfoldLines(sdp))
    {
      var separator = line.IndexOf('=');
      if (separator < 0)
      {
        continue;
      }

      var kind = line[..separator];
      var value = line[(separator + 1)..];

      switch (kind)
      {
        case "v":
          if (versionSeen)
          {
            error = "Duplicate v= line.";
            return false;
          }

          if (value != "0")
          {
            error = $"Only SDP v=0 is supported. Found: v={value}";
            return false;
          }

          versionSeen = true;
          continue;
        case "o":
          if (originSessionId is not null)
          {
            error = "Duplicate o= line.";
            return false;
          }

          var origin = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
          if (origin.Length != 6
              || !IsDigits(origin[1])
              || !long.TryParse(origin[1], NumberStyles.None, CultureInfo.InvariantCulture, out var originSessionIdValue)
              || originSessionIdValue >= long.MaxValue
              || !IsDigits(origin[2])
              || !ulong.TryParse(origin[2], NumberStyles.None, CultureInfo.InvariantCulture, out originVersion))
          {
            error = $"Malformed o= line: {line}";
            return false;
          }

          // RFC 4566 section 9 allows any 1*DIGIT here. Stored canonicalized so the stricter
          // generation rule the serializer applies (RFC 9429 section 5.2.1) round-trips.
          originSessionId = originSessionIdValue.ToString(CultureInfo.InvariantCulture);
          continue;
        case "s":
          if (sessionNameSeen)
          {
            error = "Duplicate s= line.";
            return false;
          }

          if (value.Length == 0)
          {
            error = "The s= line requires a session name of at least one character. RFC 4566 section 5.";
            return false;
          }

          sessionNameSeen = true;
          continue;
        case "t":
          if (timingSeen)
          {
            error = "Duplicate t= line.";
            return false;
          }

          var timing = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
          if (timing.Length != 2
              || !uint.TryParse(timing[0], NumberStyles.None, CultureInfo.InvariantCulture, out _)
              || !uint.TryParse(timing[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
          {
            error = $"The t= line requires two numeric time fields. RFC 4566 section 5. Found: t={value}";
            return false;
          }

          timingSeen = true;
          continue;
        case "m":
          if (!HandleMediaLine(value, ref seenMedia, ref inDataSection, ref dataSections, out error))
          {
            return false;
          }

          continue;
        case "a":
          if (!HandleAttribute(value, seenMedia, inDataSection, sessionAttributes, dataAttributes, sessionFingerprints, dataFingerprints, out error))
          {
            return false;
          }

          continue;
      }
    }

    if (!versionSeen || originSessionId is null || !sessionNameSeen || !timingSeen)
    {
      error = "Missing a mandatory session line. RFC 4566 section 5 requires v=, o=, s=, and t=.";
      return false;
    }

    if (dataSections == 0)
    {
      error = $"No offered m=application {SdpSerializer.Proto} {SdpSerializer.Format} section was found.";
      return false;
    }

    if (!dataAttributes.TryGetValue("mid", out var mid) || !IsToken(mid))
    {
      error = "The data m-section has no valid a=mid attribute. RFC 5888 section 4 defines the value as an RFC 4566 token.";
      return false;
    }

    // A BUNDLE group that omits the data mid contradicts the m-section the model is built from.
    // The serializer always names the model's mid, so accepting a mismatch would break round-trip.
    if (sessionAttributes.TryGetValue("group", out var groupValue))
    {
      var groupFields = groupValue.Split(' ', StringSplitOptions.RemoveEmptyEntries);
      if (groupFields.Length < 2
          || !groupFields[0].Equals("BUNDLE", StringComparison.OrdinalIgnoreCase)
          || !groupFields[1..].Contains(mid, StringComparer.Ordinal))
      {
        error = "The a=group:BUNDLE line does not name the data section's mid. RFC 5888 section 5 and JSEP section 4.3.1.";
        return false;
      }
    }

    if (!dataAttributes.TryGetValue("sctp-port", out var sctpPortText)
        || !IsCanonicalDigits(sctpPortText, 5)
        || !ushort.TryParse(sctpPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var sctpPort))
    {
      error = "The data m-section has no valid a=sctp-port attribute. RFC 8841 section 5 defines no default.";
      return false;
    }

    ulong maxMessageSize = DataSessionSdp.DefaultMaxMessageSize;
    if (dataAttributes.TryGetValue("max-message-size", out var maxMessageSizeText))
    {
      if (!IsCanonicalDigits(maxMessageSizeText, 20)
          || !ulong.TryParse(maxMessageSizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSize))
      {
        error = $"a=max-message-size has an invalid value: {maxMessageSizeText}";
        return false;
      }

      maxMessageSize = parsedSize;
    }

    string? tlsId = null;
    var tlsIdText = Resolve("tls-id");
    if (tlsIdText is not null)
    {
      if (!IsTlsId(tlsIdText))
      {
        error = "a=tls-id must be 20 to 255 characters of letters, digits, '+', '/', '-' or '_'. RFC 8842 section 4.";
        return false;
      }

      tlsId = tlsIdText;
    }

    IReadOnlyList<string>? iceOptions = null;
    var iceOptionsText = Resolve("ice-options");
    if (iceOptionsText is not null)
    {
      var tags = iceOptionsText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
      if (tags.Length == 0 || !tags.All(static tag => tag.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/')))
      {
        error = "a=ice-options must list space-separated tags of letters, digits, '+' or '/'. RFC 8839 section 5.6.";
        return false;
      }

      iceOptions = [.. tags.Select(static tag => tag.ToLowerInvariant())];
    }

    var iceUfrag = Resolve("ice-ufrag");
    var icePwd = Resolve("ice-pwd");
    if (string.IsNullOrEmpty(iceUfrag) || string.IsNullOrEmpty(icePwd))
    {
      error = "The session has no a=ice-ufrag or a=ice-pwd attribute. RFC 8839 section 5.4.";
      return false;
    }

    if (!IsIceUfrag(iceUfrag))
    {
      error = "a=ice-ufrag must be 4 to 256 characters of letters, digits, '+' or '/'. RFC 8839 section 5.4.";
      return false;
    }

    if (!IsIcePwd(icePwd))
    {
      error = "a=ice-pwd must be 22 to 256 characters of letters, digits, '+' or '/'. RFC 8839 section 5.4.";
      return false;
    }

    var setupValue = Resolve("setup");
    if (setupValue is null)
    {
      error = "The session has no a=setup attribute. RFC 5763 section 5.";
      return false;
    }

    if (!TryParseSetupRole(setupValue, out var setupRole, out error))
    {
      return false;
    }

    if (type is RTCSdpType.Answer or RTCSdpType.PrAnswer && setupRole == SdpSetupRole.Actpass)
    {
      error = "An answer must not use a=setup:actpass. JSEP section 5.3.1.";
      return false;
    }

    // RFC 8122 section 5 scopes the fingerprint per attribute: a media-level fingerprint
    // supersedes every session-level one, it does not merge with them by algorithm.
    var fingerprints = dataFingerprints.Count > 0 ? dataFingerprints : sessionFingerprints;
    if (!fingerprints.TryGetValue("sha-256", out var sha256Digest))
    {
      error = "The data section has no sha-256 fingerprint. RFC 8122 section 5 defines the algorithms, and browsers always send sha-256.";
      return false;
    }

    model = new DataSessionSdp
    {
      Mid = mid,
      SctpPort = sctpPort,
      IceUfrag = iceUfrag,
      IcePwd = icePwd,
      Fingerprint = new SdpFingerprint("sha-256", sha256Digest),
      Setup = setupRole,
      MaxMessageSize = maxMessageSize,
      OriginSessionId = originSessionId,
      OriginSessionVersion = originVersion,
      IceLite = sessionAttributes.ContainsKey("ice-lite"),
      IceOptions = iceOptions,
      TlsId = tlsId,
    };
    return true;

    string? Resolve(string name)
    {
      return dataAttributes.TryGetValue(name, out var mediaValue) ? mediaValue : sessionAttributes.GetValueOrDefault(name);
    }
  }

  internal static bool IsCanonicalDigits(string? text, int maxDigits)
  {
    return !string.IsNullOrEmpty(text)
        && text.Length <= maxDigits
        && text.All(char.IsAsciiDigit)
        && (text.Length == 1 || text[0] != '0');
  }

  internal static bool IsDigits(string? text)
  {
    return !string.IsNullOrEmpty(text) && text.All(char.IsAsciiDigit);
  }

  // The set is RFC 4566 section 9 token-char, required for mid values by RFC 5888 section 4.
  // The serializer applies the same predicate so a parsed model always round-trips.
  internal static bool IsToken(string? value)
  {
    return !string.IsNullOrEmpty(value) && value.All(static c => c is '!'
        or >= '#' and <= '\''
        or >= '*' and <= '+'
        or >= '-' and <= '.'
        or >= '0' and <= '9'
        or >= 'A' and <= 'Z'
        or >= '^' and <= '~');
  }

  private static bool HandleAttribute(
      string value,
      bool seenMedia,
      bool inDataSection,
      Dictionary<string, string> sessionAttributes,
      Dictionary<string, string> dataAttributes,
      Dictionary<string, byte[]> sessionFingerprints,
      Dictionary<string, byte[]> dataFingerprints,
      out string? error)
  {
    var colon = value.IndexOf(':');
    var name = (colon < 0 ? value : value[..colon]).Trim().ToLowerInvariant();
    var argument = colon < 0 ? string.Empty : value[(colon + 1)..].Trim();

    switch (name)
    {
      case "crypto":
      case "key-mgmt":
        error = $"The attribute a={name} is forbidden on a data-channel session. JSEP section 5.2.1.";
        return false;
      case "candidate":
      case "end-of-candidates":
        error = null;
        return true;
    }

    if (!seenMedia)
    {
      if (name == "mid")
      {
        error = "a=mid is a media-level attribute only. RFC 5888 section 4.";
        return false;
      }

      if (name == "sctp-port")
      {
        error = "a=sctp-port is a media-level attribute only. RFC 8841 section 5.1.";
        return false;
      }

      if (name == "max-message-size")
      {
        error = "a=max-message-size is a media-level attribute only. RFC 8841 section 6.1.";
        return false;
      }

      if (name == "fingerprint")
      {
        return TryCollectFingerprint(argument, sessionFingerprints, out error);
      }

      return TryRecord(sessionAttributes, name, argument, "session", out error);
    }

    if (!inDataSection)
    {
      error = null;
      return true;
    }

    if (name == "ice-lite")
    {
      error = "a=ice-lite is a session-level attribute only. RFC 8839 section 5.3.";
      return false;
    }

    if (name == "group")
    {
      error = "a=group is a session-level attribute only. RFC 5888 section 5.";
      return false;
    }

    if (name == "fingerprint")
    {
      return TryCollectFingerprint(argument, dataFingerprints, out error);
    }

    return TryRecord(dataAttributes, name, argument, "data section", out error);
  }

  private static bool HandleMediaLine(
      string value,
      ref bool seenMedia,
      ref bool inDataSection,
      ref int dataSections,
      out string? error)
  {
    seenMedia = true;
    var fields = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var isData = fields.Length >= 4
        && fields[0].Equals("application", StringComparison.OrdinalIgnoreCase)
        && fields[2].Equals(SdpSerializer.Proto, StringComparison.OrdinalIgnoreCase)
        && fields[3..].Any(static format => format.Equals(SdpSerializer.Format, StringComparison.OrdinalIgnoreCase));

    if (!isData)
    {
      var rejectedSection = fields.Length > 1 && fields[1] == "0";
      if (!rejectedSection)
      {
        error = $"Only a data m-section is supported. Found: m={value}";
        return false;
      }

      inDataSection = false;
      error = null;
      return true;
    }

    if (!ushort.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
    {
      error = $"The data m-section has an invalid port: m={value}";
      return false;
    }

    if (port == 0)
    {
      inDataSection = false;
      error = null;
      return true;
    }

    dataSections++;
    if (dataSections > 1)
    {
      error = "More than one data m-section is present. A data-only stack negotiates exactly one.";
      return false;
    }

    inDataSection = true;
    error = null;
    return true;
  }

  private static bool IsIcePwd(string value)
  {
    return value.Length is >= 22 and <= 256 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');
  }

  private static bool IsIceUfrag(string value)
  {
    return value.Length is >= 4 and <= 256 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');
  }

  private static bool IsTlsId(string value)
  {
    return value.Length is >= 20 and <= 255 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '-' or '_');
  }

  private static bool TryCollectFingerprint(string argument, Dictionary<string, byte[]> fingerprints, out string? error)
  {
    if (!SdpFingerprint.TryParse(argument, out var algorithm, out var digest, out error))
    {
      return false;
    }

    if (!fingerprints.TryAdd(algorithm, digest))
    {
      error = $"Duplicate a=fingerprint for {algorithm} in the same scope.";
      return false;
    }

    error = null;
    return true;
  }

  private static bool TryParseSetupRole(string? value, out SdpSetupRole role, out string? error)
  {
    switch (value?.ToLowerInvariant())
    {
      case "actpass":
        role = SdpSetupRole.Actpass;
        error = null;
        return true;
      case "active":
        role = SdpSetupRole.Active;
        error = null;
        return true;
      case "passive":
        role = SdpSetupRole.Passive;
        error = null;
        return true;
      default:
        role = SdpSetupRole.Actpass;
        error = $"a=setup must be actpass, active, or passive. Found: {value ?? "(absent)"}";
        return false;
    }
  }

  private static bool TryRecord(Dictionary<string, string> seen, string name, string value, string scope, out string? error)
  {
    if (!seen.TryAdd(name, value))
    {
      error = $"Duplicate a={name} attribute in the {scope}.";
      return false;
    }

    error = null;
    return true;
  }

  // RFC 4566 defines no folding; the wrapped attribute values in the RFC examples are display
  // artifacts. Joining leading-space continuations anyway lets pasted example SDP parse.
  // The per-line StringBuilder keeps peer-controlled fold runs linear rather than quadratic.
  private static IEnumerable<string> UnfoldLines(string sdp)
  {
    var lines = new List<string>();
    var current = new StringBuilder();
    var hasCurrent = false;
    foreach (var raw in sdp.Split('\n'))
    {
      var line = raw.TrimEnd('\r');
      if (line.Length == 0)
      {
        continue;
      }

      if (line[0] == ' ' && hasCurrent)
      {
        current.Append(line, 1, line.Length - 1);
        continue;
      }

      if (hasCurrent)
      {
        lines.Add(current.ToString());
      }

      current.Clear();
      current.Append(line);
      hasCurrent = true;
    }

    if (hasCurrent)
    {
      lines.Add(current.ToString());
    }

    return lines;
  }
}
