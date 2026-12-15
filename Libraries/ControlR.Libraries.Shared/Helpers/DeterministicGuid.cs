using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ControlR.Libraries.Shared.Helpers;

/// <summary>
/// Derives stable ids from fixed inputs. The result is a 128-bit hash truncation rather than an
/// RFC 4122 name-based UUID, so the version and variant nibbles hold hash data, not a version.
/// </summary>
public static class DeterministicGuid
{
  private const int GuidByteLength = 16;

  public static Guid Create(int seed)
  {
    Span<byte> seedBytes = stackalloc byte[sizeof(int)];
    BinaryPrimitives.WriteInt32BigEndian(seedBytes, seed);

    return FromHash(SHA256.HashData(seedBytes));
  }

  public static Guid Create(string value)
  {
    Guard.IsNotNullOrEmpty(value);

    return FromHash(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
  }

  private static Guid FromHash(byte[] hash)
  {
    return new Guid(hash[..GuidByteLength]);
  }
}
