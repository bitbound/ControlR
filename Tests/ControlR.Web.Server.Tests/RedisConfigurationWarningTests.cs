using ControlR.Libraries.TestingUtilities.Logging;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Startup is the only place an operator learns the Redis configuration leaves the deployment
/// node-local, password-less, or unencrypted, so each case has to arrive as a logging-pipeline
/// warning naming the setting.
/// </summary>
public sealed class RedisConfigurationWarningTests
{
  [Fact]
  public void LogRedisConfigurationWarnings_WhenARemoteHostIsReachedWithoutTls_Warns()
  {
    var logs = RunWarnings(
      new RedisOptions { Enabled = true, ConnectionString = "redis.example.com:6379,password=s3cret" });

    var warning = Assert.Single(logs);
    Assert.Contains("not loopback without TLS", warning.Message);
  }

  [Fact]
  public void LogRedisConfigurationWarnings_WhenRedisIsDisabled_WarnsThatTheRegistryIsInProcessOnly()
  {
    var logs = RunWarnings(new RedisOptions { Enabled = false });

    var warning = Assert.Single(logs);
    Assert.Equal(LogLevel.Warning, warning.LogLevel);
    Assert.Contains("in-process only", warning.Message);
  }

  [Fact]
  public void LogRedisConfigurationWarnings_WhenTheConnectionIsPasswordProtectedLoopback_LogsNothing()
  {
    var logs = RunWarnings(
      new RedisOptions { Enabled = true, ConnectionString = "127.0.0.1:6379,password=s3cret" });

    Assert.Empty(logs);
  }

  [Fact]
  public void LogRedisConfigurationWarnings_WhenTheConnectionStringHasNoPassword_Warns()
  {
    var logs = RunWarnings(new RedisOptions { Enabled = true, ConnectionString = "127.0.0.1:6379" });

    var warning = Assert.Single(logs);
    Assert.Contains("no password", warning.Message);
  }

  [Fact]
  public void LogRedisConfigurationWarnings_WhenTheConnectionStringIsMalformed_LogsNothing()
  {
    // Registration fail-fasts on a malformed string before the server starts, so the warning path
    // sees the same input only through a direct call and must not throw there.
    var logs = RunWarnings(
      new RedisOptions { Enabled = true, ConnectionString = "127.0.0.1:6379,instanceName=legacy" });

    Assert.Empty(logs);
  }

  private static IReadOnlyList<CapturedLog> RunWarnings(RedisOptions options)
  {
    var provider = new CapturingLoggerProvider();
    var builder = Host.CreateEmptyApplicationBuilder(null);
    builder.Services.AddSingleton<IOptions<RedisOptions>>(new OptionsWrapper<RedisOptions>(options));
    builder.Logging.AddProvider(provider);

    using var host = builder.Build();

    host.LogRedisConfigurationWarnings();

    return provider.Logs;
  }
}