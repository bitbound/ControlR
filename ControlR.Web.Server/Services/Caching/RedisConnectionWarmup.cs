using StackExchange.Redis;

namespace ControlR.Web.Server.Services.Caching;

/// <summary>
/// Pings Redis during host start, so the first agent-facing cache touch does not pay the connect
/// timeout of a dial that has not happened yet.
/// </summary>
/// <remarks>
/// The multiplexer is resolved inside <see cref="ExecuteAsync"/> rather than injected because its
/// factory dials synchronously. BackgroundService starts that method on a background thread, so the
/// dial never holds up host start. A Redis that is down stays a degraded deployment. The health
/// check reports it and the multiplexer reconnects on its own.
/// </remarks>
internal sealed class RedisConnectionWarmup(
  IServiceProvider serviceProvider,
  ILogger<RedisConnectionWarmup> logger) : BackgroundService
{
  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    try
    {
      var multiplexer = serviceProvider.GetRequiredService<IConnectionMultiplexer>();
      await multiplexer.GetDatabase().PingAsync().WaitAsync(stoppingToken);
    }
    catch (Exception ex)
    {
      // Degraded, not fatal. The health check surfaces it and the multiplexer reconnects.
      logger.LogWarning(ex, "Redis warmup ping failed; the connection will be retried on demand.");
    }
  }
}