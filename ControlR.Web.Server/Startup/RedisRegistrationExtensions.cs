using System.Net;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace ControlR.Web.Server.Startup;

public static class RedisRegistrationExtensions
{
  internal const string HealthCheckName = "redis";
  internal const string ReadyTag = "ready";

  private const int ConnectRetryCount = 1;
  private const int ConnectTimeoutMilliseconds = 2000;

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
  /// The multiplexer is the only thing this registers on purpose. The consumers that would read
  /// from it, such as the distributed locks and pub/sub in #386, arrive later, and each gets its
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
      return builder;
    }

    if (string.IsNullOrWhiteSpace(redisOptions.ConnectionString))
    {
      throw new InvalidOperationException(
        "RedisOptions:Enabled is true, but RedisOptions:ConnectionString is not configured. " +
        "Set RedisOptions:ConnectionString to this deployment's StackExchange.Redis connection " +
        "string, or set RedisOptions:Enabled to false.");
    }

    var configurationOptions = ConfigurationOptions.Parse(redisOptions.ConnectionString);

    // A Redis that is down, or that comes up after this server, is a degraded deployment rather
    // than one that refuses to boot. The client retries the connection on its own.
    configurationOptions.AbortOnConnectFail = false;
    configurationOptions.ConnectTimeout = ConnectTimeoutMilliseconds;
    configurationOptions.ConnectRetry = ConnectRetryCount;

    if (GetInsecureConfigurationWarning(configurationOptions) is string warning)
    {
      Console.WriteLine(warning);
    }

    // One multiplexer per node. It is thread safe and reconnects without help, so every consumer
    // shares this instance rather than opening a pool of its own.
    builder.Services.AddSingleton<IConnectionMultiplexer>(
      _ => ConnectionMultiplexer.Connect(configurationOptions));

    builder.Services
      .AddHealthChecks()
      .AddCheck<RedisHealthCheck>(
        HealthCheckName,
        failureStatus: HealthStatus.Degraded,
        tags: [ReadyTag],
        // /health maps every registered check under a 5 second request timeout. Without a bound of
        // its own, a Redis that is unreachable can spend that whole budget, and the readiness probe
        // then drops a node that is otherwise serving fine. The framework turns a timeout here into
        // the failure status above rather than an unhealthy one.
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
      // A path to a unix socket is local by construction, so it is left alone rather than
      // guessed at as an address that needs TLS.
      var host = endpoint switch
      {
        DnsEndPoint dns => dns.Host,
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
      var roundTrip = await multiplexer.GetDatabase().PingAsync();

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
