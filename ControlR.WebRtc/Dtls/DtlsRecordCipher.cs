using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ControlR.WebRtc.Dtls;

// AES-128-GCM protection of RFC 5288 section 3 for the records one side sends. The same
// construction decrypts, with the explicit nonce taken from the record instead of assumed.
internal sealed class DtlsRecordCipher : IDisposable
{
  public const int ExplicitNonceLength = 8;
  public const int FixedIvLength = 4;
  public const int KeyLength = 16;
  public const int NonceLength = FixedIvLength + ExplicitNonceLength;
  public const int TagLength = 16;

  // RFC 5246 section 6.2.3.3 has the AEAD cover the sequence number, type, version, and length.
  private const int AdditionalDataLength = 13;

  private readonly byte[] _fixedIv;
  private readonly AesGcm _gcm;

  public DtlsRecordCipher(ReadOnlySpan<byte> key, ReadOnlySpan<byte> fixedIv)
  {
    ArgumentOutOfRangeException.ThrowIfNotEqual(key.Length, KeyLength);
    ArgumentOutOfRangeException.ThrowIfNotEqual(fixedIv.Length, FixedIvLength);
    _gcm = new AesGcm(key, TagLength);
    _fixedIv = fixedIv.ToArray();
  }

  public void Dispose()
  {
    _gcm.Dispose();
  }

  // Writes the explicit nonce, ciphertext, and tag of RFC 5288 section 3 into destination and
  // returns the length written. The explicit nonce is the 64-bit sequence number, which that
  // section permits, so a retransmission under a new record sequence number never repeats a nonce.
  public int Protect(ulong sequence, DtlsContentType type, ReadOnlySpan<byte> plaintext, Span<byte> destination)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, ExplicitNonceLength + plaintext.Length + TagLength);
    Span<byte> nonce = stackalloc byte[NonceLength];
    _fixedIv.CopyTo(nonce);
    BinaryPrimitives.WriteUInt64BigEndian(nonce[FixedIvLength..], sequence);
    BinaryPrimitives.WriteUInt64BigEndian(destination[..ExplicitNonceLength], sequence);
    Span<byte> additionalData = stackalloc byte[AdditionalDataLength];
    WriteAdditionalData(additionalData, sequence, type, plaintext.Length);
    _gcm.Encrypt(
        nonce,
        plaintext,
        destination[ExplicitNonceLength..(ExplicitNonceLength + plaintext.Length)],
        destination[(ExplicitNonceLength + plaintext.Length)..(ExplicitNonceLength + plaintext.Length + TagLength)],
        additionalData);
    return ExplicitNonceLength + plaintext.Length + TagLength;
  }

  // RFC 6347 section 4.1.2.1 lets a receiver discard a record that fails authentication instead
  // of alerting, so a failure returns false.
  public bool TryUnprotect(ulong sequence, DtlsContentType type, ReadOnlySpan<byte> ciphertext, Span<byte> destination, out int plaintextLength)
  {
    plaintextLength = 0;
    if (ciphertext.Length < ExplicitNonceLength + TagLength)
    {
      return false;
    }

    var bodyLength = ciphertext.Length - ExplicitNonceLength - TagLength;
    if (destination.Length < bodyLength)
    {
      return false;
    }

    Span<byte> nonce = stackalloc byte[NonceLength];
    _fixedIv.CopyTo(nonce);
    ciphertext[..ExplicitNonceLength].CopyTo(nonce[FixedIvLength..]);
    Span<byte> additionalData = stackalloc byte[AdditionalDataLength];
    WriteAdditionalData(additionalData, sequence, type, bodyLength);
    try
    {
      _gcm.Decrypt(
          nonce,
          ciphertext.Slice(ExplicitNonceLength, bodyLength),
          ciphertext.Slice(ExplicitNonceLength + bodyLength, TagLength),
          destination[..bodyLength],
          additionalData);
    }
    catch (CryptographicException)
    {
      return false;
    }

    plaintextLength = bodyLength;
    return true;
  }

  // The sequence number is the 64-bit value of RFC 6347 section 4.1.2.1, epoch then sequence.
  private static void WriteAdditionalData(Span<byte> destination, ulong sequence, DtlsContentType type, int plaintextLength)
  {
    BinaryPrimitives.WriteUInt64BigEndian(destination, sequence);
    destination[8] = (byte)type;
    destination[9] = DtlsVersion.Major;
    destination[10] = DtlsVersion.Minor;
    BinaryPrimitives.WriteUInt16BigEndian(destination[11..], (ushort)plaintextLength);
  }
}
