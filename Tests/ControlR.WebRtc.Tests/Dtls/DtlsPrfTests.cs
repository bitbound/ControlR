using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsPrfTests
{
  // Vectors from the MIT-licensed pion-dtls test file pkg/crypto/prf/prf_test.go, read 2026-12-17.
  private static readonly byte[] _clientRandom = Convert.FromHexString("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
  private static readonly byte[] _masterSecret = Convert.FromHexString(
      "916abf9da55973e13614ae0a3f5d3f37"
      + "b023ba129aee02cc9134338127cd7049"
      + "781c8e19fc1eb2a7387ac06ae237344c");
  private static readonly byte[] _preMasterSecret = Convert.FromHexString("df4a291baa1eb7cfa6934b29b474baad2697e29f1f920dcc77c8a0a088447624");
  private static readonly byte[] _serverRandom = Convert.FromHexString("707172737475767778797a7b7c7d7e7f808182838485868788898a8b8c8d8e8f");

  [OptInFact("ControlR_RunWebRtcTests")]
  public void KeyBlock_MatchesThePionDtlsTestVector()
  {
    // RFC 5246 section 6.3 orders the block as client key, server key, client IV, server IV.
    var expected = Convert.FromHexString(
        "1b7d117c7d5f690bc263cae8ef60af0f"
        + "1878acc22ad8bdd8c601a617126f6354"
        + "0eb20906"
        + "f781fad2");

    Assert.Equal(expected, DtlsPrf.KeyBlock(_masterSecret, _clientRandom, _serverRandom, expected.Length));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void MasterSecret_MatchesThePionDtlsTestVector()
  {
    Assert.Equal(_masterSecret, DtlsPrf.MasterSecret(_preMasterSecret, _clientRandom, _serverRandom));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void PSha256_LongerOutputExtendsTheShorterOne()
  {
    var shorter = DtlsPrf.PSha256(_masterSecret, "key expansion"u8, _serverRandom, _clientRandom, 33);
    var longer = DtlsPrf.PSha256(_masterSecret, "key expansion"u8, _serverRandom, _clientRandom, 100);

    Assert.Equal(33, shorter.Length);
    Assert.Equal(shorter, longer[..33]);
    Assert.Equal(100, longer.Length);
  }
}
