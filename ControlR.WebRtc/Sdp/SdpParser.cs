using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace ControlR.WebRtc.Sdp;

public static class SdpParser
{
    public static DataSessionSdp Parse(string sdp)
    {
        if (!TryParse(sdp, out var model, out var error))
        {
            throw new SdpParseException(error ?? "The SDP is not a valid data-channel session description.");
        }

        return model;
    }

    public static bool TryParse(string sdp, [NotNullWhen(true)] out DataSessionSdp? model, out string? error)
    {
        model = null;
        string? mid = null;
        string? iceUfrag = null;
        string? icePwd = null;
        string? fingerprint = null;
        string? setup = null;
        ushort? sctpPort = null;
        uint? maxMessageSize = null;
        var dataSections = 0;
        var inDataSection = false;

        foreach (var line in UnfoldLines(sdp))
        {
            var separator = line.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            var type = line[..separator];
            var value = line[(separator + 1)..];

            if (type == "m")
            {
                if (IsDataLine(value))
                {
                    dataSections++;
                    if (dataSections > 1)
                    {
                        error = "More than one data m-section is present. A data-only stack negotiates exactly one.";
                        return false;
                    }

                    inDataSection = true;
                    continue;
                }

                var fields = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var rejectedSection = fields.Length > 1 && fields[1] == "0";
                if (!rejectedSection)
                {
                    error = $"Only a data m-section is supported. Found: {line}";
                    return false;
                }

                inDataSection = false;
                continue;
            }

            if (type != "a")
            {
                continue;
            }

            var colon = value.IndexOf(':');
            var name = (colon < 0 ? value : value[..colon]).Trim();
            var argument = colon < 0 ? string.Empty : value[(colon + 1)..].Trim();

            switch (name.ToLowerInvariant())
            {
                case "crypto":
                case "key-mgmt":
                case "ice-lite":
                    error = $"The attribute a={name} is forbidden on a data-channel session. JSEP section 5.2.1.";
                    return false;
                case "mid" when inDataSection:
                    mid = argument;
                    break;
                case "sctp-port" when inDataSection:
                    if (!ushort.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
                    {
                        error = $"a=sctp-port has an invalid value: {argument}";
                        return false;
                    }

                    sctpPort = port;
                    break;
                case "max-message-size" when inDataSection:
                    if (!uint.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var messageSize))
                    {
                        error = $"a=max-message-size has an invalid value: {argument}";
                        return false;
                    }

                    maxMessageSize = messageSize;
                    break;
                case "ice-ufrag":
                    iceUfrag = argument;
                    break;
                case "ice-pwd":
                    icePwd = argument;
                    break;
                case "fingerprint":
                    fingerprint = argument;
                    break;
                case "setup":
                    setup = argument;
                    break;
            }
        }

        if (dataSections == 0)
        {
            error = $"No m=application {SdpSerializer.Proto} {SdpSerializer.Format} section was found.";
            return false;
        }

        if (string.IsNullOrEmpty(mid))
        {
            error = "The data m-section has no a=mid attribute.";
            return false;
        }

        if (string.IsNullOrEmpty(iceUfrag) || string.IsNullOrEmpty(icePwd))
        {
            error = "The session has no a=ice-ufrag or a=ice-pwd attribute. RFC 8839 section 5.4.";
            return false;
        }

        if (sctpPort is null or 0)
        {
            error = "The data m-section has no a=sctp-port attribute. RFC 8841 section 5 defines no default.";
            return false;
        }

        if (!TryParseFingerprint(fingerprint, out var algorithm, out var digest, out error))
        {
            return false;
        }

        if (!TryParseSetupRole(setup, out var setupRole, out error))
        {
            return false;
        }

        model = new DataSessionSdp
        {
            Mid = mid,
            SctpPort = sctpPort.Value,
            IceUfrag = iceUfrag,
            IcePwd = icePwd,
            Fingerprint = new SdpFingerprint(algorithm, digest),
            Setup = setupRole,
            MaxMessageSize = maxMessageSize,
        };
        return true;
    }

    private static bool IsDataLine(string mlineValue)
    {
        var fields = mlineValue.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 4
            && fields[0].Equals("application", StringComparison.OrdinalIgnoreCase)
            && fields[2].Equals(SdpSerializer.Proto, StringComparison.OrdinalIgnoreCase)
            && fields[3..].Any(static format => format.Equals(SdpSerializer.Format, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParseFingerprint(string? value, out string algorithm, out byte[] digest, out string? error)
    {
        algorithm = string.Empty;
        digest = [];

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "The session has no a=fingerprint attribute. JSEP section 5.2.1 makes negotiation fail without one.";
            return false;
        }

        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            error = $"a=fingerprint has no digest: {value}";
            return false;
        }

        var hex = string.Concat(parts.Skip(1).SelectMany(static part => part).Where(static c => Uri.IsHexDigit(c)));
        if (hex.Length == 0 || hex.Length % 2 != 0)
        {
            error = $"a=fingerprint has a malformed digest: {value}";
            return false;
        }

        algorithm = parts[0].ToLowerInvariant();
        digest = Convert.FromHexString(hex);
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

    private static IEnumerable<string> UnfoldLines(string sdp)
    {
        var lines = new List<string>();
        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == ' ' && lines.Count > 0)
            {
                lines[^1] += line[1..];
                continue;
            }

            lines.Add(line);
        }

        return lines;
    }
}
