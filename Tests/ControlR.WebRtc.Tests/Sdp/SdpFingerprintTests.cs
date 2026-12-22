using ControlR.WebRtc.Sdp;

namespace ControlR.WebRtc.Tests.Sdp;

public class SdpFingerprintTests
{
  private static readonly byte[] _sha256Digest = Convert.FromHexString("12DF3E5D496B19E57CAB4AADB9B13F82183B540212DF3E5D496B19E57CAB4AAD");

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenAlgorithmNull_ThrowsArgumentNullException()
  {
#pragma warning disable CS8625 // Testing the runtime guard for a null argument.
    Assert.Throws<ArgumentNullException>(() => new SdpFingerprint(null, new byte[32]));
#pragma warning restore CS8625
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenAlgorithmUnsupported_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => new SdpFingerprint("md5", new byte[16]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Constructor_WhenDigestLengthWrongForAlgorithm_ThrowsArgumentException()
  {
    Assert.Throws<ArgumentException>(static () => new SdpFingerprint("sha-256", new byte[20]));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Digest_WhenSourceOrReturnedArrayMutated_StoredValueUnchanged()
  {
    var source = (byte[])_sha256Digest.Clone();
    var fingerprint = new SdpFingerprint("sha-256", source);

    source[0] = 0x00;
    var handedOut = fingerprint.Digest;
    handedOut[0] = 0x00;

    Assert.Equal(0x12, fingerprint.Digest[0]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Equals_WhenDigestBytesAreEqualButDistinctArrays_ReturnsTrue()
  {
    var first = new SdpFingerprint("sha-256", (byte[])_sha256Digest.Clone());
    var second = new SdpFingerprint("sha-256", (byte[])_sha256Digest.Clone());

    Assert.Equal(first, second);
    Assert.Equal(first.GetHashCode(), second.GetHashCode());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ToString_FormatsAlgorithmAndColonSeparatedDigest()
  {
    var fingerprint = new SdpFingerprint("sha-256", _sha256Digest);

    Assert.Equal("sha-256 12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD:B9:B1:3F:82:18:3B:54:02:12:DF:3E:5D:49:6B:19:E5:7C:AB:4A:AD", fingerprint.ToString());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenOctetNotTwoHexDigits_ReturnsFalse()
  {
    var parsed = SdpFingerprint.TryParse("sha-256 " + string.Join(':', Enumerable.Repeat("Z", 32)), out _, out _, out _);

    Assert.False(parsed);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryParse_WhenValueNull_ThrowsArgumentNullException()
  {
#pragma warning disable CS8625 // Testing the runtime guard for a null argument.
    Assert.Throws<ArgumentNullException>(() => SdpFingerprint.TryParse(null, out _, out _, out _));
#pragma warning restore CS8625
  }
}
