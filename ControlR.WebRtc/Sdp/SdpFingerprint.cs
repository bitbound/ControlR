using System.Globalization;

namespace ControlR.WebRtc.Sdp;

public sealed record SdpFingerprint
{
    private static readonly Dictionary<string, int> _digestByteLengths = new(StringComparer.Ordinal)
    {
        ["sha-1"] = 20,
        ["sha-224"] = 28,
        ["sha-256"] = 32,
        ["sha-384"] = 48,
        ["sha-512"] = 64,
    };

    private readonly byte[] _digest;

    public SdpFingerprint(string algorithm, byte[] digest)
    {
        ArgumentNullException.ThrowIfNull(digest);

        Algorithm = algorithm.ToLowerInvariant();
        if (!_digestByteLengths.TryGetValue(Algorithm, out var expected))
        {
            throw new ArgumentException($"Unsupported fingerprint algorithm '{algorithm}'. RFC 8122 section 5.", nameof(algorithm));
        }

        if (digest.Length != expected)
        {
            throw new ArgumentException($"A {Algorithm} digest must be {expected} bytes.", nameof(digest));
        }

        _digest = (byte[])digest.Clone();
    }

    public string Algorithm { get; }

    public byte[] Digest => (byte[])_digest.Clone();

    public string HexDigest => string.Join(':', Convert.ToHexString(_digest).Chunk(2).Select(static pair => new string(pair)));

    public static bool TryParse(string value, out string algorithm, out byte[] digest, out string? error)
    {
        algorithm = string.Empty;
        digest = [];

        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            error = $"a=fingerprint must name an algorithm and a digest: {value}";
            return false;
        }

        var normalized = parts[0].ToLowerInvariant();
        if (!_digestByteLengths.TryGetValue(normalized, out var expected))
        {
            error = $"Unsupported fingerprint algorithm '{parts[0]}'. RFC 8122 section 5.";
            return false;
        }

        var octets = parts[1].Split(':');
        if (octets.Length != expected)
        {
            error = $"a=fingerprint {normalized} digest must be {expected} colon-separated octets: {value}";
            return false;
        }

        var bytes = new byte[octets.Length];
        for (var i = 0; i < octets.Length; i++)
        {
            if (octets[i].Length != 2 || !Uri.IsHexDigit(octets[i][0]) || !Uri.IsHexDigit(octets[i][1]))
            {
                error = $"a=fingerprint digest octets must be two hex digits: {value}";
                return false;
            }

            bytes[i] = byte.Parse(octets[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        algorithm = normalized;
        digest = bytes;
        error = null;
        return true;
    }

    public bool Equals(SdpFingerprint? other)
    {
        return other is not null
            && Algorithm == other.Algorithm
            && _digest.AsSpan().SequenceEqual(other._digest);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Algorithm, StringComparer.Ordinal);
        foreach (var current in _digest)
        {
            hash.Add(current);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => $"{Algorithm} {HexDigest}";
}
