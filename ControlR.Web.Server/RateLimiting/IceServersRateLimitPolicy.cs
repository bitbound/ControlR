using System.Security.Claims;
using System.Threading.RateLimiting;

namespace ControlR.Web.Server.RateLimiting;

/// <summary>
/// Bounds ice-server fetches per authenticated principal. Each call can mint a paid Cloudflare
/// TURN credential, so the partition follows the identity rather than the route.
/// </summary>
public static class IceServersRateLimitPolicy
{
  public const string PolicyName = nameof(IceServersRateLimitPolicy);

  public static Func<HttpContext, RateLimitPartition<string>> Create()
  {
    return httpContext =>
    {
      var principal = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? httpContext.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";

      return RateLimitPartition.GetFixedWindowLimiter(
        principal,
        _ => new FixedWindowRateLimiterOptions
        {
          PermitLimit = 30,
          Window = TimeSpan.FromMinutes(1),
          QueueLimit = 0,
          AutoReplenishment = true
        });
    };
  }
}
