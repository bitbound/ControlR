using System.Globalization;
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
    ArgumentNullException.ThrowIfNull(model);
    if (!SdpParser.IsToken(model.Mid))
    {
      throw new ArgumentException("The mid must be an RFC 4566 token. RFC 5888 section 4.", nameof(model.Mid));
    }

    if (!SdpParser.IsCanonicalDigits(model.OriginSessionId, 19)
        || !long.TryParse(model.OriginSessionId, NumberStyles.None, CultureInfo.InvariantCulture, out var originSessionId)
        || originSessionId >= long.MaxValue)
    {
      throw new ArgumentException("The origin session id must be decimal digits below 2^63-1. RFC 9429 section 5.2.1.", nameof(model.OriginSessionId));
    }

    if (!IsIceUfrag(model.IceUfrag))
    {
      throw new ArgumentException("a=ice-ufrag must be 4 to 32 characters of letters, digits, '+' or '/'. RFC 8839 section 5.4 caps the sent attribute at 32 characters.", nameof(model.IceUfrag));
    }

    if (!IsIcePwd(model.IcePwd))
    {
      throw new ArgumentException("a=ice-pwd must be 22 to 256 characters of letters, digits, '+' or '/'. RFC 8839 section 5.4.", nameof(model.IcePwd));
    }

    if (model.TlsId is not null && !IsTlsId(model.TlsId))
    {
      throw new ArgumentException("a=tls-id must be 20 to 255 characters of letters, digits, '+', '/', '-' or '_'. RFC 8842 section 4.", nameof(model.TlsId));
    }

    if (model.Fingerprint.Algorithm != "sha-256")
    {
      throw new ArgumentException("The negotiated fingerprint must use sha-256. The parser accepts no other algorithm, and browsers always send sha-256.", nameof(model.Fingerprint));
    }

    if (model.IceOptions is not null)
    {
      if (model.IceOptions.Count == 0)
      {
        throw new ArgumentException("An a=ice-options list must carry at least one tag. RFC 8839 section 5.6. Leave the property null to omit the attribute.", nameof(model.IceOptions));
      }

      foreach (var tag in model.IceOptions)
      {
        if (tag.Length == 0 || !tag.All(static c => (char.IsAsciiLetterOrDigit(c) || c is '+' or '/') && !char.IsAsciiLetterUpper(c)))
        {
          throw new ArgumentException("a=ice-options tags must be lower-case letters, digits, '+' or '/'. RFC 8839 section 5.6 defines the tags, and the parser canonicalizes received tags.", nameof(model.IceOptions));
        }
      }
    }

    var builder = new StringBuilder();
    builder.Append("v=0\r\n");
    builder.Append($"o=- {model.OriginSessionId} {model.OriginSessionVersion} IN IP4 127.0.0.1\r\n");
    builder.Append("s=-\r\n");
    builder.Append("t=0 0\r\n");

    // Offerers set the RFC 9429 section 5.2.1 set; an answerer echoes only what the offer carried,
    // per section 5.3.1.
    if (model.IceOptions is { Count: > 0 })
    {
      builder.Append($"a=ice-options:{string.Join(' ', model.IceOptions)}\r\n");
    }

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
    if (model.TlsId is not null)
    {
      builder.Append($"a=tls-id:{model.TlsId}\r\n");
    }

    return builder.ToString();
  }

  private static bool IsIcePwd(string value) => value.Length is >= 22 and <= 256 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');

  // The receive bound is 256 (parser); the send bound is 32 per RFC 8839 section 5.4.
  private static bool IsIceUfrag(string value) => value.Length is >= 4 and <= 32 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/');

  private static bool IsTlsId(string value) => value.Length is >= 20 and <= 255 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '-' or '_');

  private static string SetupToString(SdpSetupRole role) => role switch
  {
    SdpSetupRole.Actpass => "actpass",
    SdpSetupRole.Active => "active",
    SdpSetupRole.Passive => "passive",
    _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown setup role."),
  };
}
