using System.Security.Cryptography;
using System.Text;

namespace ControlR.WebRtc.Turn;

// The credential form of the TURN REST API (draft-uberti-behave-turn-rest), the mechanism Eturnal's
// use_forward_turn_secret and coTURN's static-auth-secret verify: a username of
// "<unix expiry>[:<user>]" and a password that is HMAC-SHA1 over that username keyed by the secret.
// The hash runs over UTF-8 because a server recomputes it from the bytes the USERNAME attribute
// carried, and RFC 8489 section 10.2 pins those to UTF-8.
public sealed record TurnLongTermCredentials(string Username, string Password)
{
  public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(30);

  // The REST credential is short-lived by design, and the ceiling also keeps the expiry addition
  // far from DateTimeOffset overflow.
  public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(1);

  // A shorter lifetime truncates to the current second, and the relay rejects it on sight.
  private static readonly TimeSpan _minLifetime = TimeSpan.FromSeconds(1);

  // The password stays out of the representation, so logging credentials cannot leak it.
  public override string ToString() => $"TurnLongTermCredentials {{ Username = {Username}, Password = redacted }}";

  public static TurnLongTermCredentials Generate(
      string secret,
      string? username = null,
      TimeSpan? lifetime = null,
      DateTimeOffset? now = null)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(secret);

    var effectiveLifetime = lifetime ?? DefaultLifetime;
    ArgumentOutOfRangeException.ThrowIfLessThan(effectiveLifetime, _minLifetime);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(effectiveLifetime, MaxLifetime);

    var expiry = (now ?? DateTimeOffset.UtcNow) + effectiveLifetime;
    var name = username is { Length: > 0 }
        ? $"{expiry.ToUnixTimeSeconds()}:{username}"
        : $"{expiry.ToUnixTimeSeconds()}";

    using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(secret));
    return new TurnLongTermCredentials(name, Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(name))));
  }
}
