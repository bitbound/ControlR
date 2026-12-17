using ControlR.Libraries.TestingUtilities;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using System.Runtime.CompilerServices;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// Creates a TestServer for full end-to-end integration/functional tests.
/// Use <see cref="TestAppBuilder"/> for service-only tests.
/// </summary>
internal static class TestWebServerBuilder
{
  // One key ring for the whole suite. Without this every host generates its own RSA-2048 key and
  // persists it into its own fresh database, hundreds of times per suite run. DataProtection
  // serializes file access with its own locks, so concurrent hosts and suite runs may share it.
  private static readonly Lazy<string> _dataProtectionKeyDirectory = new(() =>
  {
    var path = Path.Combine(Path.GetTempPath(), "controlr-tests-dataprotection");
    Directory.CreateDirectory(path);
    return path;
  });
  public static async Task<TestWebServer> CreateTestServer(
    ITestOutputHelper testOutput,
    [CallerMemberName] string testDatabaseName = "",
    bool useInMemoryDatabase = true,
    IReadOnlyDictionary<string, string?>? settings = null,
    Action<IServiceCollection>? configureServices = null)
  {
    WebApplicationFactory<Program>? factory;
    var timeProvider = new FakeTimeProvider(DateTimeOffset.Now);
    // The GUID leads because PostgreSQL truncates identifiers at 63 bytes, so a trailing GUID
    // disappears under a long test name and theory cases land in one database.
    var uniqueDatabaseName = $"{Guid.NewGuid()}-{testDatabaseName}";
    string? appConnectionString = null;

    if (useInMemoryDatabase)
    {
      factory = new TestWebApplicationFactory()
        .WithWebHostBuilder(builder =>
        {
          builder.UseEnvironment("Testing");
          builder.UseSetting("AppOptions:UseInMemoryDatabase", $"{useInMemoryDatabase}");
          builder.UseSetting("AppOptions:InMemoryDatabaseName", uniqueDatabaseName);
          ApplySettings(builder, settings);

          builder.ConfigureTestServices(timeProvider, testOutput, configureServices);
        });
    }
    else
    {
      var connectionInfo = await PostgresTestContainer.GetConnectionInfo();
      await PostgresTemplateDatabase.EnsureTemplate();
      var databaseName = await PostgresTestContainer.CreateDatabase(
        uniqueDatabaseName,
        PostgresTemplateDatabase.TemplateDatabaseName);
      appConnectionString = connectionInfo.GetAppConnectionString(databaseName);

      factory = new TestWebApplicationFactory()
        .WithWebHostBuilder(builder =>
        {
          builder.UseEnvironment("Testing");
          builder.UseSetting("AppOptions:UseInMemoryDatabase", $"{useInMemoryDatabase}");
          builder.UseSetting("AppOptions:InMemoryDatabaseName", string.Empty);
          builder.UseSetting("POSTGRES_USER", connectionInfo.Username);
          builder.UseSetting("POSTGRES_PASSWORD", connectionInfo.Password);
          builder.UseSetting("POSTGRES_HOST", connectionInfo.Host);
          builder.UseSetting("POSTGRES_PORT", $"{connectionInfo.Port}");
          builder.UseSetting("POSTGRES_DB", databaseName);
          ApplySettings(builder, settings);

          builder.ConfigureTestServices(timeProvider, testOutput, configureServices);
        });
    }


    return new TestWebServer(timeProvider, factory, appConnectionString);
  }

  private static void ApplySettings(IWebHostBuilder builder, IReadOnlyDictionary<string, string?>? settings)
  {
    if (settings is null)
    {
      return;
    }

    foreach (var (key, value) in settings)
    {
      builder.UseSetting(key, value);
    }
  }

  private static IWebHostBuilder ConfigureTestServices(
    this IWebHostBuilder builder,
    FakeTimeProvider timeProvider,
    ITestOutputHelper testOutput,
    Action<IServiceCollection>? configureServices = null)
  {
    builder.ConfigureServices(services =>
    {
      // Hosted loops must not run in a test host: each PeriodicBackgroundService starts its
      // OnStartingAsync sweep at host start and keeps ticking against the test database, and
      // background-service tests resolve the singletons from TestApp and invoke them directly.
      var controlrHostedServices = services
        .Where(d => d.ServiceType == typeof(IHostedService)
          && d.ImplementationFactory?.Method.DeclaringType?.Assembly == typeof(WebApplicationBuilderExtensions).Assembly)
        .ToList();
      foreach (var descriptor in controlrHostedServices)
      {
        _ = services.Remove(descriptor);
      }

      _ = services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(_dataProtectionKeyDirectory.Value))
        .SetApplicationName("ControlR.Tests");

      _ = services.ReplaceSingleton<TimeProvider, FakeTimeProvider>(timeProvider);
      configureServices?.Invoke(services);
    });

    builder.ConfigureLogging(logging =>
    {
      logging.ClearProviders();
      logging.AddProvider(new XunitLoggerProvider(testOutput));
    });

    return builder;
  }
}