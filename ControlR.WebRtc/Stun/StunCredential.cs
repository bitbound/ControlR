using System.Security.Cryptography;
using System.Text;

namespace ControlR.WebRtc.Stun;

// The key a MESSAGE-INTEGRITY attribute is computed with. ICE signs with the session password,
// and TURN signs with a digest derived from its long-term credential.
public sealed class StunCredential
{
  private StunCredential(byte[] key)
  {
    Key = key;
  }

  public ReadOnlyMemory<byte> Key { get; }

  // RFC 8489 section 10.2: the long-term credential key is the MD5 of the username, the realm,
  // and the password joined by colons, each with its quotes and trailing nulls removed.
  public static StunCredential LongTerm(string username, string realm, string password)
  {
    ArgumentNullException.ThrowIfNull(username);
    ArgumentNullException.ThrowIfNull(realm);
    ArgumentNullException.ThrowIfNull(password);
    var key = MD5.HashData(Encoding.UTF8.GetBytes($"{Strip(username)}:{Strip(realm)}:{Strip(password)}"));
    return new StunCredential(key);
  }

  // RFC 8489 section 9.1.1: the short-term credential key is the password.
  public static StunCredential ShortTerm(string password)
  {
    ArgumentNullException.ThrowIfNull(password);
    return new StunCredential(Encoding.UTF8.GetBytes(password));
  }

  private static string Strip(string value)
  {
    var stripped = value.TrimEnd('\0');
    return stripped.Length >= 2 && stripped[0] == '"' && stripped[^1] == '"' ? stripped[1..^1] : stripped;
  }
}
