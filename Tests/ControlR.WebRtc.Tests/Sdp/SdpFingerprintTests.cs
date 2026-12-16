using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Tests.Sdp;

public class SdpFingerprintTests
{
    private static readonly byte[] _sha256Digest = Convert.FromHexString("12DF3E5D496B19E57CAB4AADB9B13F82183B540212DF3E5D496B19E57CAB4AAD");

    [Fact]
    public void Constructor_WhenAlgorithmUnsupported_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => new SdpFingerprint("md5", new byte[16]));
    }

    [Fact]
    public void Constructor_WhenDigestLengthWrongForAlgorithm_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(static () => new SdpFingerprint("sha-256", new byte[20]));
    }

    [Fact]
    public void Equals_WhenDigestBytesAreEqualButDistinctArrays_ReturnsTrue()
    {
        var first = new SdpFingerprint("sha-256", (byte[])_sha256Digest.Clone());
        var second = new SdpFingerprint("sha-256", (byte[])_sha256Digest.Clone());

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void TryParse_WhenOctetNotTwoHexDigits_ReturnsFalse()
    {
        var parsed = SdpFingerprint.TryParse("sha-256 " + string.Join(':', Enumerable.Repeat("Z", 32)), out _, out _, out _);

        Assert.False(parsed);
    }
}
