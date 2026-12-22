namespace ControlR.WebRtc.Dtls;

// The key block of RFC 5246 section 6.3 for TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256, which
// needs no MAC keys: two 16-byte keys then two 4-byte fixed IVs.
internal sealed class DtlsConnectionKeys
{
  private const int BlockLength = (2 * DtlsRecordCipher.KeyLength) + (2 * DtlsRecordCipher.FixedIvLength);

  public DtlsConnectionKeys(ReadOnlySpan<byte> masterSecret, ReadOnlySpan<byte> clientRandom, ReadOnlySpan<byte> serverRandom)
  {
    var keyBlock = DtlsPrf.KeyBlock(masterSecret, clientRandom, serverRandom, BlockLength);
    var ivOffset = 2 * DtlsRecordCipher.KeyLength;
    ClientWriteCipher = new DtlsRecordCipher(keyBlock.AsSpan(0, DtlsRecordCipher.KeyLength), keyBlock.AsSpan(ivOffset, DtlsRecordCipher.FixedIvLength));
    ServerWriteCipher = new DtlsRecordCipher(keyBlock.AsSpan(DtlsRecordCipher.KeyLength, DtlsRecordCipher.KeyLength), keyBlock.AsSpan(ivOffset + DtlsRecordCipher.FixedIvLength, DtlsRecordCipher.FixedIvLength));
  }

  public DtlsRecordCipher ClientWriteCipher { get; }
  public DtlsRecordCipher ServerWriteCipher { get; }
}
