using System.Security.Cryptography;

namespace ControlR.WebRtc.Dtls;

// The TLS 1.2 pseudorandom function of RFC 5246 section 5. Every suite this stack uses has
// SHA-256 as its PRF hash, so the function is P_SHA256.
internal static class DtlsPrf
{
  // RFC 5246 section 8.1 fixes the master secret at 48 bytes.
  public const int MasterSecretLength = 48;

  private const int Sha256Length = 32;

  public static byte[] ClientFinishedVerifyData(ReadOnlySpan<byte> masterSecret, ReadOnlySpan<byte> handshakeHash)
  {
    return PSha256(masterSecret, "client finished"u8, handshakeHash, [], DtlsFinishedMessage.VerifyDataLength);
  }

  // RFC 7627 section 4 derives the extended master secret from the session hash in place of the two randoms.
  public static byte[] ExtendedMasterSecret(ReadOnlySpan<byte> preMasterSecret, ReadOnlySpan<byte> sessionHash)
  {
    return PSha256(preMasterSecret, "extended master secret"u8, sessionHash, [], MasterSecretLength);
  }

  // RFC 5246 section 6.3 expands the key block from the server random followed by the client random.
  public static byte[] KeyBlock(ReadOnlySpan<byte> masterSecret, ReadOnlySpan<byte> clientRandom, ReadOnlySpan<byte> serverRandom, int length)
  {
    return PSha256(masterSecret, "key expansion"u8, serverRandom, clientRandom, length);
  }

  public static byte[] MasterSecret(ReadOnlySpan<byte> preMasterSecret, ReadOnlySpan<byte> clientRandom, ReadOnlySpan<byte> serverRandom)
  {
    return PSha256(preMasterSecret, "master secret"u8, clientRandom, serverRandom, MasterSecretLength);
  }

  // P_SHA256(secret, label + seed) of RFC 5246 section 5, truncated or extended to length bytes.
  // The seed arrives in two parts so callers need not concatenate their randoms.
  public static byte[] PSha256(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> label, ReadOnlySpan<byte> seed, ReadOnlySpan<byte> seedTail, int length)
  {
    var labelAndSeed = new byte[label.Length + seed.Length + seedTail.Length];
    label.CopyTo(labelAndSeed.AsSpan());
    seed.CopyTo(labelAndSeed.AsSpan(label.Length));
    seedTail.CopyTo(labelAndSeed.AsSpan(label.Length + seed.Length));

    var key = secret.ToArray();
    var output = new byte[length];
    var block = Array.Empty<byte>();
    var chunk = Array.Empty<byte>();
    var input = Array.Empty<byte>();
    try
    {
      // A(1) = HMAC(secret, label + seed), then each block is HMAC(secret, A(i) + label + seed).
      block = HmacSha256(key, labelAndSeed);
      var offset = 0;
      while (offset < output.Length)
      {
        input = new byte[block.Length + labelAndSeed.Length];
        block.CopyTo(input, 0);
        labelAndSeed.CopyTo(input, block.Length);
        chunk = HmacSha256(key, input);
        chunk.AsSpan(0, Math.Min(Sha256Length, output.Length - offset)).CopyTo(output.AsSpan(offset));
        offset += Sha256Length;
        var nextBlock = HmacSha256(key, block);
        CryptographicOperations.ZeroMemory(block);
        block = nextBlock;
        CryptographicOperations.ZeroMemory(input);
        CryptographicOperations.ZeroMemory(chunk);
      }

      return output;
    }
    finally
    {
      // Every intermediate here is derived from the secret, so none of them outlives the call.
      CryptographicOperations.ZeroMemory(key);
      CryptographicOperations.ZeroMemory(block);
      CryptographicOperations.ZeroMemory(chunk);
      CryptographicOperations.ZeroMemory(input);
    }
  }

  public static byte[] ServerFinishedVerifyData(ReadOnlySpan<byte> masterSecret, ReadOnlySpan<byte> handshakeHash)
  {
    return PSha256(masterSecret, "server finished"u8, handshakeHash, [], DtlsFinishedMessage.VerifyDataLength);
  }

  private static byte[] HmacSha256(byte[] key, byte[] data)
  {
    using var hmac = new HMACSHA256(key);
    return hmac.ComputeHash(data);
  }
}
