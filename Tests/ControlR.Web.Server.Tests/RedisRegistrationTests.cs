using ControlR.Web.Server.Services.Caching;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Pins the registration contract of <see cref="RedisRegistrationExtensions"/>: Redis is absent
/// unless the section says otherwise, and when it is present the server holds exactly one
/// multiplexer and reports on it through a check that can never drain the node.
/// </summary>
/// <remarks>
/// The connection itself stays unwitnessed here. Opening a real multiplexer needs a Redis to talk
/// to, and the value of doing that is the same <c>AbortOnConnectFail</c> flag this reads from the
/// library, so it is covered by hand against a container instead of by a second tier of fixtures.
/// </remarks>
public class RedisRegistrationTests
{
  // Never dialed. Everything here stops at the container, and this keeps the enabled path from
  // throwing for the lack of a connection string.
  private const string ConnectionString = "127.0.0.1:6379,password=unused-here,ssl=false";

  [Fact]
  public void AddControlrRedis_WhenDisabled_RegistersNeitherMultiplexerNorRedisCheck()
  {
    var builder = CreateBuilder(
      Pair("RedisOptions:Enabled", "false"),
      Pair("RedisOptions:ConnectionString", ConnectionString));

    builder.AddControlrRedis();

    AssertNoRedisRegistrations(builder.Services);
  }

  [Fact]
  public void AddControlrRedis_WhenEnabledWithABlankConnectionString_ThrowsNamingTheSetting()
  {
    var builder = CreateBuilder(
      Pair("RedisOptions:Enabled", "true"),
      Pair("RedisOptions:ConnectionString", "   "));

    var exception = Assert.Throws<InvalidOperationException>(() => builder.AddControlrRedis());

    Assert.Contains("RedisOptions:ConnectionString", exception.Message);
  }

  [Fact]
  public void AddControlrRedis_WhenEnabled_RegistersOneSingletonMultiplexerAndAReadyOnlyRedisCheck()
  {
    var builder = CreateBuilder(
      Pair("RedisOptions:Enabled", "true"),
      Pair("RedisOptions:ConnectionString", ConnectionString));

    builder.AddControlrRedis();

    var multiplexer = Assert.Single(
      builder.Services,
      descriptor => descriptor.ServiceType == typeof(IConnectionMultiplexer));
    Assert.Equal(ServiceLifetime.Singleton, multiplexer.Lifetime);
    Assert.NotNull(multiplexer.ImplementationFactory);

    // "live" belongs to /alive, which answers whether the process is up. A Redis outage is not a
    // reason to stop answering that, so a check tagged live here would take the node out of the
    // load balancer over something the node itself is doing fine at.
    using var provider = builder.Services.BuildServiceProvider();
    var registration = Assert.Single(RedisRegistrations(provider));
    Assert.Contains("ready", registration.Tags);
    Assert.DoesNotContain("live", registration.Tags);
    Assert.Equal(HealthStatus.Degraded, registration.FailureStatus);

    // /health answers for every check under one 5 second request timeout, so a check that waits on
    // Redis for that long takes the probe with it and the node loses traffic it could still serve.
    Assert.Equal(TimeSpan.FromSeconds(1), registration.Timeout);
  }

  [Fact]
  public void AddControlrRedis_WhenTheConnectionStringHasNoEndpoint_ThrowsNamingTheSetting()
  {
    var builder = CreateBuilder(
      Pair("RedisOptions:Enabled", "true"),
      Pair("RedisOptions:ConnectionString", "password=secret"));

    var exception = Assert.Throws<InvalidOperationException>(() => builder.AddControlrRedis());

    Assert.Contains("RedisOptions:ConnectionString", exception.Message);
  }

  [Fact]
  public void AddControlrRedis_WhenTheConnectionStringIsMalformed_ThrowsNamingTheSetting()
  {
    // instanceName is the keyword the RedisOptions remarks document as dropped, so a connection
    // string migrated from an older deployment is the realistic way to hit a parse failure.
    const string connectionString = "127.0.0.1:6379,instanceName=legacy";
    var builder = CreateBuilder(
      Pair("RedisOptions:Enabled", "true"),
      Pair("RedisOptions:ConnectionString", connectionString));

    var exception = Assert.Throws<InvalidOperationException>(() => builder.AddControlrRedis());

    Assert.Contains("RedisOptions:ConnectionString", exception.Message);
    Assert.IsAssignableFrom<ArgumentException>(exception.InnerException);
    // The raw string can carry a password, so the message must not echo it.
    Assert.DoesNotContain(connectionString, exception.Message);
  }

  [Fact]
  public void AddControlrRedis_WhenTheSectionIsAbsent_RegistersNeitherMultiplexerNorRedisCheck()
  {
    var builder = CreateBuilder();

    builder.AddControlrRedis();

    AssertNoRedisRegistrations(builder.Services);
  }

  [Fact]
  public void AddControlrRedis_WritesNothingToTheConsole()
  {
    // The startup warnings belong to the logging pipeline (HostExtensions.LogRedisConfigurationWarnings),
    // which a deployed server's log aggregator reads, not to stdout.
    var disabled = CaptureRegistrationOutput(
      Pair("RedisOptions:Enabled", "false"),
      Pair("RedisOptions:ConnectionString", ConnectionString));

    // A password-less endpoint is what trips the insecure-connection warning.
    var enabled = CaptureRegistrationOutput(
      Pair("RedisOptions:Enabled", "true"),
      Pair("RedisOptions:ConnectionString", "127.0.0.1:6379"));

    Assert.DoesNotContain("RedisOptions", disabled);
    Assert.DoesNotContain("RedisOptions", enabled);
  }

  [Fact]
  public void GetInsecureConfigurationWarning_StaysSilentForAPasswordProtectedLoopbackConnection()
  {
    var warning = RedisRegistrationExtensions.GetInsecureConfigurationWarning(
      ConfigurationOptions.Parse("127.0.0.1:6379,password=secret,ssl=false"));

    Assert.Null(warning);
  }

  [Fact]
  public void GetInsecureConfigurationWarning_StaysSilentForARemoteHostWithTls()
  {
    var warning = RedisRegistrationExtensions.GetInsecureConfigurationWarning(
      ConfigurationOptions.Parse("redis.example.com:6379,password=secret,ssl=true"));

    Assert.Null(warning);
  }

  [Fact]
  public void GetInsecureConfigurationWarning_StaysSilentForAUnixSocketPath()
  {
    // A bare socket path parses to a DnsEndPoint whose host is the path, so it must not be
    // warned about as a network host that needs TLS.
    var warning = RedisRegistrationExtensions.GetInsecureConfigurationWarning(
      ConfigurationOptions.Parse("/tmp/redis.sock,password=secret,ssl=false"));

    Assert.Null(warning);
  }

  [Fact]
  public void GetInsecureConfigurationWarning_StaysSilentForTheSocketEndpointSyntax()
  {
    // The "!path" form is the library's unix socket syntax and parses to a
    // UnixDomainSocketEndPoint rather than a DnsEndPoint.
    var warning = RedisRegistrationExtensions.GetInsecureConfigurationWarning(
      ConfigurationOptions.Parse("!/tmp/redis.sock,password=secret,ssl=false"));

    Assert.Null(warning);
  }

  [Fact]
  public void GetInsecureConfigurationWarning_WarnsWhenANonLoopbackHostIsReachedWithoutTls()
  {
    var warning = RedisRegistrationExtensions.GetInsecureConfigurationWarning(
      ConfigurationOptions.Parse("redis.example.com:6379,password=secret,ssl=false"));

    Assert.NotNull(warning);
    Assert.Contains("TLS", warning);
  }

  [Fact]
  public void GetInsecureConfigurationWarning_WarnsWhenTheConnectionStringCarriesNoPassword()
  {
    var warning = RedisRegistrationExtensions.GetInsecureConfigurationWarning(
      ConfigurationOptions.Parse("127.0.0.1:6379,ssl=false"));

    Assert.NotNull(warning);
    Assert.Contains("password", warning);
  }

  [Fact]
  public async Task RedisHealthCheck_PingsThroughTheMultiplexerFromTheContainer()
  {
    var multiplexer = new Mock<IConnectionMultiplexer>();
    var database = new Mock<IDatabase>();
    database.Setup(database => database.PingAsync(It.IsAny<CommandFlags>()))
      .ReturnsAsync(TimeSpan.FromMilliseconds(2));
    multiplexer.Setup(multiplexer => multiplexer.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
      .Returns(database.Object);

    var result = await RunRedisCheckAsync(multiplexer.Object);

    Assert.Equal(HealthStatus.Healthy, result.Status);

    // Without this the check could pass by dialing a connection of its own, which is the second
    // pool per node that sharing one multiplexer exists to prevent.
    multiplexer.Verify(
      multiplexer => multiplexer.GetDatabase(It.IsAny<int>(), It.IsAny<object>()),
      Times.Once);
  }

  [Fact]
  public async Task RedisHealthCheck_WhenRedisRefusesTheCommand_ReportsDegradedWithTheException()
  {
    var failure = new RedisException("It was not possible to connect to the redis server.");
    var result = await RunFailingRedisCheckAsync(failure);

    Assert.Equal(HealthStatus.Degraded, result.Status);
    Assert.Same(failure, result.Exception);
  }

  [Fact]
  public async Task RedisHealthCheck_WhenTheBudgetTokenFires_StopsWaitingForRedis()
  {
    var multiplexer = new Mock<IConnectionMultiplexer>();
    var database = new Mock<IDatabase>();
    // PingAsync takes no cancellation token, so a slow Redis keeps this task running past the
    // probe's budget. The check must stop waiting on its own token instead of hanging on it.
    database.Setup(database => database.PingAsync(It.IsAny<CommandFlags>()))
      .Returns(async () =>
      {
        await Task.Delay(2000);
        return TimeSpan.FromMilliseconds(1);
      });
    multiplexer.Setup(multiplexer => multiplexer.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
      .Returns(database.Object);

    var check = new RedisHealthCheck(multiplexer.Object);
    using var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

    await Assert.ThrowsAnyAsync<OperationCanceledException>(
      () => check.CheckHealthAsync(new HealthCheckContext(), budget.Token));
  }

  [Fact]
  public async Task RedisHealthCheck_WhenTheCommandTimesOut_ReportsDegradedWithTheException()
  {
    var failure = new TimeoutException("The timeout was exceeded.");
    var result = await RunFailingRedisCheckAsync(failure);

    Assert.Equal(HealthStatus.Degraded, result.Status);
    Assert.Same(failure, result.Exception);
  }

  private static void AssertNoRedisRegistrations(IServiceCollection services)
  {
    Assert.DoesNotContain(
      services,
      descriptor => descriptor.ServiceType == typeof(IConnectionMultiplexer));

    using var provider = services.BuildServiceProvider();
    Assert.Empty(RedisRegistrations(provider));
  }

  private static string CaptureRegistrationOutput(params KeyValuePair<string, string?>[] settings)
  {
    var builder = CreateBuilder(settings);
    var originalOut = Console.Out;
    var captured = new StringWriter();

    try
    {
      Console.SetOut(captured);
      builder.AddControlrRedis();
    }
    finally
    {
      Console.SetOut(originalOut);
    }

    return captured.ToString();
  }

  private static WebApplicationBuilder CreateBuilder(params KeyValuePair<string, string?>[] settings)
  {
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
      EnvironmentName = "Testing",
    });

    // Drops the JSON, environment variable, and command line sources the web host adds, so a Redis
    // section on the machine running these tests cannot decide what the assertions below see.
    builder.Configuration.Sources.Clear();

    if (settings.Length > 0)
    {
      builder.Configuration.AddInMemoryCollection(settings);
    }

    return builder;
  }

  private static KeyValuePair<string, string?> Pair(string key, string? value) => new(key, value);

  /// <summary>
  /// The configured checks, as <c>AddHealthChecks</c> hands them to the health-check service. A
  /// check added through <c>AddCheck</c> exists only inside these options, never as a service
  /// descriptor, so reading the options is the only way to see what this server would run.
  /// </summary>
  private static IReadOnlyList<HealthCheckRegistration> RedisRegistrations(IServiceProvider provider)
  {
    return provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
      .Where(registration => registration.Name == RedisRegistrationExtensions.HealthCheckName)
      .ToList();
  }

  private static async Task<HealthCheckResult> RunFailingRedisCheckAsync(Exception failure)
  {
    var multiplexer = new Mock<IConnectionMultiplexer>();
    var database = new Mock<IDatabase>();
    database.Setup(database => database.PingAsync(It.IsAny<CommandFlags>())).ThrowsAsync(failure);
    multiplexer.Setup(multiplexer => multiplexer.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
      .Returns(database.Object);

    return await RunRedisCheckAsync(multiplexer.Object);
  }

  private static async Task<HealthCheckResult> RunRedisCheckAsync(IConnectionMultiplexer multiplexer)
  {
    var builder = CreateBuilder(
      Pair("RedisOptions:Enabled", "true"),
      Pair("RedisOptions:ConnectionString", ConnectionString));

    builder.AddControlrRedis();

    // Replaces the multiplexer the registration would have built with one this test controls. The
    // check only sees it if it resolves it from the container.
    var descriptor = Assert.Single(
      builder.Services,
      descriptor => descriptor.ServiceType == typeof(IConnectionMultiplexer));
    builder.Services.Remove(descriptor);
    builder.Services.AddSingleton(multiplexer);

    using var provider = builder.Services.BuildServiceProvider();
    var registration = Assert.Single(RedisRegistrations(provider));
    var context = new HealthCheckContext { Registration = registration };

    return await registration.Factory(provider).CheckHealthAsync(context, TestContext.Current.CancellationToken);
  }
}
