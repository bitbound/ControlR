using System.Threading.RateLimiting;

namespace ControlR.Web.Server.RateLimiting;

/// <summary>
/// Bounds concurrent script-result intake so a fleet finishing together cannot overwhelm the endpoint.
/// One global concurrency partition caps in-flight uploads. A refusal is a 429 the agent retries. The
/// per-endpoint body size limit is the second line of defense behind this.
/// </summary>
public static class ScriptResultIntakeRateLimitPolicy
{
  public const string PolicyName = nameof(ScriptResultIntakeRateLimitPolicy);

  public static Func<HttpContext, RateLimitPartition<string>> Create()
  {
    return _ => RateLimitPartition.GetConcurrencyLimiter(
      "script-result-intake",
      _ => new ConcurrencyLimiterOptions
      {
        PermitLimit = 256,
        QueueLimit = 0
      });
  }
}
