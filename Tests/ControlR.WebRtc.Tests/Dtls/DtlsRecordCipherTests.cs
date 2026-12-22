using System.Buffers.Binary;
using System.Security.Cryptography;
using ControlR.WebRtc.Dtls;

namespace ControlR.WebRtc.Tests.Dtls;

public class DtlsRecordCipherTests
{
  private const ulong Sequence = (1ul << 48) | 9;

  // The key block of the pion-dtls PRF test vector.
  private static readonly byte[] _clientIv = Convert.FromHexString("0eb20906");
  private static readonly byte[] _clientKey = Convert.FromHexString("1b7d117c7d5f690bc263cae8ef60af0f");
  private static readonly byte[] _plaintext = Convert.FromHexString("05060708");
  private static readonly byte[] _serverIv = Convert.FromHexString("f781fad2");
  private static readonly byte[] _serverKey = Convert.FromHexString("1878acc22ad8bdd8c601a617126f6354");

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Protect_MatchesAesGcmOverTheRfc5288NonceAndAdditionalData()
  {
    using var cipher = new DtlsRecordCipher(_clientKey, _clientIv);
    var record = ProtectWithClientKey(cipher);

    // RFC 5288 section 3 builds the nonce from the fixed IV and the explicit nonce the record carries.
    var explicitNonce = new byte[DtlsRecordCipher.ExplicitNonceLength];
    BinaryPrimitives.WriteUInt64BigEndian(explicitNonce, Sequence);
    Assert.Equal(explicitNonce, record[..DtlsRecordCipher.ExplicitNonceLength]);
    byte[] nonce = [.. _clientIv, .. explicitNonce];

    var body = new byte[_plaintext.Length];
    var tag = new byte[DtlsRecordCipher.TagLength];
    using var gcm = new AesGcm(_clientKey, DtlsRecordCipher.TagLength);
    gcm.Encrypt(nonce, _plaintext, body, tag, AdditionalData(Sequence, DtlsContentType.ApplicationData));
    Assert.Equal(body, record[DtlsRecordCipher.ExplicitNonceLength..^DtlsRecordCipher.TagLength]);
    Assert.Equal(tag, record[^DtlsRecordCipher.TagLength..]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Protect_TryUnprotect_RoundTripsARecord()
  {
    using var cipher = new DtlsRecordCipher(_serverKey, _serverIv);
    var record = new byte[DtlsRecordCipher.ExplicitNonceLength + _plaintext.Length + DtlsRecordCipher.TagLength];
    _ = cipher.Protect(Sequence, DtlsContentType.Handshake, _plaintext, record);
    var plaintext = new byte[_plaintext.Length];

    Assert.True(cipher.TryUnprotect(Sequence, DtlsContentType.Handshake, record, plaintext, out var plaintextLength));
    Assert.Equal(_plaintext, plaintext);
    Assert.Equal(_plaintext.Length, plaintextLength);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryUnprotect_UsesTheExplicitNonceCarriedInTheRecord()
  {
    // RFC 5288 section 3 lets the sender choose any distinct explicit nonce, so the receiver must take it from the record.
    var explicitNonce = Convert.FromHexString("1122334455667788");
    byte[] nonce = [.. _clientIv, .. explicitNonce];
    var body = new byte[_plaintext.Length];
    var tag = new byte[DtlsRecordCipher.TagLength];
    using (var gcm = new AesGcm(_clientKey, DtlsRecordCipher.TagLength))
    {
      gcm.Encrypt(nonce, _plaintext, body, tag, AdditionalData(Sequence, DtlsContentType.ApplicationData));
    }

    using var cipher = new DtlsRecordCipher(_clientKey, _clientIv);
    var plaintext = new byte[_plaintext.Length];

    Assert.True(cipher.TryUnprotect(Sequence, DtlsContentType.ApplicationData, [.. explicitNonce, .. body, .. tag], plaintext, out _));
    Assert.Equal(_plaintext, plaintext);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(DtlsRecordCipher.ExplicitNonceLength - 1)]
  [InlineData(DtlsRecordCipher.ExplicitNonceLength)]
  [InlineData(DtlsRecordCipher.ExplicitNonceLength + 1)]
  public void TryUnprotect_WhenAByteWasAltered_ReturnsFalse(int index)
  {
    using var cipher = new DtlsRecordCipher(_clientKey, _clientIv);
    var record = ProtectWithClientKey(cipher);
    record[index] ^= 0x80;
    var plaintext = new byte[_plaintext.Length];

    Assert.False(cipher.TryUnprotect(Sequence, DtlsContentType.ApplicationData, record, plaintext, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryUnprotect_WhenTheRecordIsShorterThanItsOverhead_ReturnsFalse()
  {
    using var cipher = new DtlsRecordCipher(_clientKey, _clientIv);
    Assert.False(cipher.TryUnprotect(Sequence, DtlsContentType.ApplicationData, new byte[23], new byte[16], out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryUnprotect_WhenTheSequenceTypeOrKeyDiffers_ReturnsFalse()
  {
    using var clientCipher = new DtlsRecordCipher(_clientKey, _clientIv);
    using var serverCipher = new DtlsRecordCipher(_serverKey, _serverIv);
    var record = ProtectWithClientKey(clientCipher);
    var plaintext = new byte[_plaintext.Length];

    Assert.False(clientCipher.TryUnprotect(Sequence + 1, DtlsContentType.ApplicationData, record, plaintext, out _));
    Assert.False(clientCipher.TryUnprotect(Sequence, DtlsContentType.Handshake, record, plaintext, out _));
    Assert.False(serverCipher.TryUnprotect(Sequence, DtlsContentType.ApplicationData, record, plaintext, out _));
  }

  // RFC 6347 section 4.1.2.1 makes the AAD the 64-bit epoch and sequence, type, version, and length.
  private static byte[] AdditionalData(ulong sequence, DtlsContentType type)
  {
    var additionalData = new byte[13];
    BinaryPrimitives.WriteUInt64BigEndian(additionalData, sequence);
    additionalData[8] = (byte)type;
    additionalData[9] = 254;
    additionalData[10] = 253;
    BinaryPrimitives.WriteUInt16BigEndian(additionalData.AsSpan(11), (ushort)_plaintext.Length);
    return additionalData;
  }

  private static byte[] ProtectWithClientKey(DtlsRecordCipher cipher, ulong sequence = Sequence, DtlsContentType type = DtlsContentType.ApplicationData)
  {
    var record = new byte[DtlsRecordCipher.ExplicitNonceLength + _plaintext.Length + DtlsRecordCipher.TagLength];
    _ = cipher.Protect(sequence, type, _plaintext, record);
    return record;
  }
}
