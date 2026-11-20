using StackExchange.Redis;

namespace ControlR.Web.Server.Startup;

/// <summary>
/// Opens the multiplexer connection during host start instead of on the first agent-facing cache
/// touch, so a handshake or beat never pays the connect timeout. The multiplexer is resolved inside
/// the background task, not injected, so the synchronous dial does not run on the host start thread.
/// A Redis that is down stays a degraded deployment; the health check reports it and the multiplexer
/// reconnects on its own.
/// </summary>
// TODO: Move to a dedicated namespace and file.  Also, use BackgroundService instead of task discard.

internal sealed class RedisConnectionWarmup(
  IServiceProvider serviceProvider,
  ILogger<RedisConnectionWarmup> logger) : IHostedService
{
  public Task StartAsync(CancellationToken cancellationToken)
  {
    _ = Task.Run(
      async () =>
      {
        try
        {
          var multiplexer = serviceProvider.GetRequiredService<IConnectionMultiplexer>();
          await multiplexer.GetDatabase().PingAsync();
        }
        catch (Exception ex)
        {
          // Degraded, not fatal. The health check surfaces it and the multiplexer reconnects.
          logger.LogWarning(ex, "Redis warmup ping failed; the connection will be retried on demand.");
        }
      },
      cancellationToken);

    return Task.CompletedTask;
  }

  public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
