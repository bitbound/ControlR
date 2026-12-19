using System.Security.Cryptography;
using System.Text;

namespace ControlR.WebRtc.Turn;

// The time-limited credential of the TURN REST API (RFC 9295): a username of
// "<unix expiry>[:<user>]" and a password that is HMAC-SHA1 over that username keyed by the
// shared secret. Eturnal and coTURN both verify it from the secret alone, so a server that holds
// the secret can mint without calling them.
public sealed record TurnLongTermCredentials(string Username, string Password)
{
  public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(30);

  // The password stays out of the representation, so logging credentials cannot leak it.
  public override string ToString() => $"TurnLongTermCredentials {{ Username = {Username}, Password = redacted }}";

  public static TurnLongTermCredentials Generate(
      string secret,
      string? username = null,
      TimeSpan? lifetime = null,
      DateTimeOffset? now = null)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(secret);

    var expiry = (now ?? DateTimeOffset.UtcNow) + (lifetime ?? DefaultLifetime);
    var name = username is { Length: > 0 }
        ? $"{expiry.ToUnixTimeSeconds()}:{username}"
        : $"{expiry.ToUnixTimeSeconds()}";

    using var hmac = new HMACSHA1(Encoding.ASCII.GetBytes(secret));
    return new TurnLongTermCredentials(name, Convert.ToBase64String(hmac.ComputeHash(Encoding.ASCII.GetBytes(name))));
  }
}
