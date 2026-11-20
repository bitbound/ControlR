using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace ControlR.Web.Server.Services.Caching;

/// <summary>
/// Pings Redis through the multiplexer this server already holds, so the probe cannot open a second
/// connection pool behind the one everything else uses.
/// </summary>
internal sealed class RedisHealthCheck(IConnectionMultiplexer multiplexer) : IHealthCheck
{
  public async Task<HealthCheckResult> CheckHealthAsync(
    HealthCheckContext context,
    CancellationToken cancellationToken = default)
  {
    try
    {
      // PingAsync takes no token, so the probe's budget is enforced here rather than by the
      // library. A canceled wait surfaces as OperationCanceledException, which the health check
      // framework reports as the registration's failure status.
      var roundTrip = await multiplexer.GetDatabase().PingAsync().WaitAsync(cancellationToken);

      return HealthCheckResult.Healthy($"PONG in {roundTrip.TotalMilliseconds:F1} ms.");
    }
    catch (RedisException ex)
    {
      return HealthCheckResult.Degraded("Redis did not answer PING.", ex);
    }
    catch (TimeoutException ex)
    {
      return HealthCheckResult.Degraded("Redis did not answer PING before the timeout.", ex);
    }
  }
}