using System.Net;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace ControlR.Web.Server.Startup;

public static class RedisRegistrationExtensions
{
  internal const string HealthCheckName = "redis";
  internal const string ReadyTag = "ready";

  private const int AsyncTimeoutMilliseconds = 1000;
  private const int ConnectRetryCount = 1;
  private const int ConnectTimeoutMilliseconds = 1000;

  /// <summary>
  /// Registers this node's single connection multiplexer and the health check that reports on it,
  /// when <see cref="RedisOptions"/> is enabled. When it is not, nothing is registered at all and
  /// the server starts with no Redis present.
  /// </summary>
  /// <remarks>
  /// <para>
  /// <see cref="ConfigurationOptions.AbortOnConnectFail"/> is what keeps an unreachable Redis from
  /// stopping the server. Left at its default of true, <c>ConnectionMultiplexer.Connect</c>
  /// throws instead. The check reports that state as degraded rather than unhealthy, so the node
  /// keeps taking traffic and an operator still sees why it is unhappy.
  /// </para>
  /// <para>
  /// The multiplexer and the distributed cache that rides it are all this registers. Further
  /// consumers, such as the distributed locks and pub/sub in #386, arrive later, and each gets its
  /// own entry options and invalidation rules once there is a real access pattern to judge them
  /// against.
  /// </para>
  /// </remarks>
  public static IHostApplicationBuilder AddControlrRedis(this IHostApplicationBuilder builder)
  {
    builder.Services.Configure<RedisOptions>(
      builder.Configuration.GetSection(RedisOptions.SectionKey));

    var redisOptions = builder.Configuration
      .GetSection(RedisOptions.SectionKey)
      .Get<RedisOptions>() ?? new RedisOptions();

    if (!redisOptions.Enabled)
    {
      // HybridCache requires an IDistributedCache in Development and throws at construction without
      // one, so give it an in-process L2 when Redis is off. That keeps the single-instance shape
      // (both levels in memory) and lets the server boot in every environment.
      builder.Services.AddDistributedMemoryCache();

      // Without a shared L2 the connection registry is node-local. That is the supported
      // single-instance shape, but a scale-out deployment that forgets to enable Redis would silently
      // split ownership per node, so make the shape observable at startup rather than fail quietly.
      Console.WriteLine(
        "RedisOptions:Enabled is false. The device connection registry is in-process only; " +
        "running more than one server node in this shape splits device ownership per node.");
      return builder;
    }

    if (string.IsNullOrWhiteSpace(redisOptions.ConnectionString))
    {
      throw new InvalidOperationException(
        "RedisOptions:Enabled is true, but RedisOptions:ConnectionString is not configured. " +
        "Set RedisOptions:ConnectionString to this deployment's StackExchange.Redis connection " +
        "string, or set RedisOptions:Enabled to false.");
    }

    ConfigurationOptions configurationOptions;
    try
    {
      configurationOptions = ConfigurationOptions.Parse(redisOptions.ConnectionString);
    }
    catch (ArgumentException ex)
    {
      // The parse failure can name a keyword value, so it stays in the inner exception rather
      // than the message, where a misplaced password would land in the startup log.
      throw new InvalidOperationException(
        "RedisOptions:ConnectionString is not a valid StackExchange.Redis connection string. " +
        "Check it for unsupported keywords or malformed values, or set RedisOptions:Enabled to " +
        "false.",
        ex);
    }

    if (configurationOptions.EndPoints.Count == 0)
    {
      throw new InvalidOperationException(
        "RedisOptions:ConnectionString does not contain a Redis endpoint. Add host:port to the " +
        "connection string, or set RedisOptions:Enabled to false.");
    }

    // A Redis that is down, or that comes up after this server, is a degraded deployment rather
    // than one that refuses to boot. The client retries the connection on its own.
    configurationOptions.AbortOnConnectFail = false;

    // These keywords are forced rather than defaulted. The health probe below owns a 1 second
    // budget and its first call pays the initial connect, so the library's budgets are held at
    // or under the probe's.
    configurationOptions.ConnectTimeout = ConnectTimeoutMilliseconds;
    configurationOptions.ConnectRetry = ConnectRetryCount;
    configurationOptions.AsyncTimeout = AsyncTimeoutMilliseconds;

    if (GetInsecureConfigurationWarning(configurationOptions) is string warning)
    {
      Console.WriteLine(warning);
    }

    // One multiplexer per node. It is thread safe and reconnects without help, so every consumer
    // shares this instance rather than opening a pool of its own.
    builder.Services.AddSingleton<IConnectionMultiplexer>(
      _ => ConnectionMultiplexer.Connect(configurationOptions));

    // The distributed cache rides the same multiplexer, so the connection registry's HybridCache
    // gets a Redis L2 without a second pool. When Redis is disabled the disabled branch above
    // registers an in-process L2 instead, which is the single-instance shape.
    builder.Services.AddStackExchangeRedisCache(_ => { });
    builder.Services.AddOptions<RedisCacheOptions>()
      .Configure<IConnectionMultiplexer>((options, multiplexer) =>
        options.ConnectionMultiplexerFactory = () => Task.FromResult(multiplexer));

    // Dial the multiplexer on a background start path so the first agent-facing L2 touch does not
    // block a handshake or beat for the connect timeout.
    builder.Services.AddHostedService<RedisConnectionWarmup>();

    builder.Services
      .AddHealthChecks()
      .AddCheck<RedisHealthCheck>(
        HealthCheckName,
        failureStatus: HealthStatus.Degraded,
        tags: [ReadyTag],
        // /health maps every registered check under a 5 second request timeout. The check observes
        // this token and the library budgets above stay within it, so a Redis that is down or slow
        // reports Degraded on time instead of spending the request budget and dropping a node that
        // is otherwise serving fine. The framework turns a timeout here into the failure status
        // above rather than an unhealthy one.
        timeout: TimeSpan.FromSeconds(1));

    return builder;
  }

  /// <summary>
  /// Returns the startup warning for a connection string that leaves Redis reachable without a
  /// password, or in the clear over a network an attacker could share. Returns null when neither
  /// applies.
  /// </summary>
  /// <remarks>
  /// Both cases warn rather than throw. A password-less Redis on the loopback interface is a
  /// normal single host deployment, and an unencrypted hop between two containers on one bridge
  /// network is the topology the shipped compose file describes. Blocking either would refuse a
  /// deployment that is fine, and the option to fix it is the operator's.
  /// </remarks>
  internal static string? GetInsecureConfigurationWarning(ConfigurationOptions options)
  {
    if (string.IsNullOrWhiteSpace(options.Password))
    {
      return "RedisOptions:ConnectionString has no password, so any client that can reach Redis " +
        "can read and write everything this server stores there. Require a password on Redis and " +
        "add password= to the connection string.";
    }

    if (!options.Ssl && HasNonLoopbackEndpoint(options.EndPoints))
    {
      return "RedisOptions:ConnectionString reaches a host that is not loopback without TLS, so " +
        "the commands and everything stored in them cross the network in the clear. Add ssl=true " +
        "to the connection string, or keep Redis on the same host as this server.";
    }

    return null;
  }

  private static bool HasNonLoopbackEndpoint(IEnumerable<EndPoint> endpoints)
  {
    foreach (var endpoint in endpoints)
    {
      // A unix socket is local by construction. The "!path" form falls through below as a
      // UnixDomainSocketEndPoint, and a bare path parses to a DnsEndPoint whose host starts
      // with "/", so neither is warned about as a network host that needs TLS.
      var host = endpoint switch
      {
        DnsEndPoint dns when !dns.Host.StartsWith('/') => dns.Host,
        IPEndPoint ip => ip.Address.ToString(),
        _ => null
      };

      if (host is not null && !IsLoopbackHost(host))
      {
        return true;
      }
    }

    return false;
  }

  private static bool IsLoopbackHost(string host)
  {
    return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
      (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
  }
}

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
