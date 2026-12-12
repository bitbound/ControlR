
namespace ControlR.ApiClient;

/// <summary>
/// An access token and the refresh token that renews it. Compared by reference, because the instance
/// identifies the exact token a request carried.
/// </summary>
internal sealed class BearerCredential(
  string accessToken,
  string refreshToken,
  DateTimeOffset expiresAt,
  TimeSpan? lifetime)
{
  public string AccessToken { get; } = accessToken;
  public DateTimeOffset ExpiresAt { get; } = expiresAt;
  public TimeSpan? Lifetime { get; } = lifetime;
  public string RefreshToken { get; } = refreshToken;
}
