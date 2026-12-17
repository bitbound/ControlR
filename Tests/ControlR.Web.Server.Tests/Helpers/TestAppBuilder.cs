using System.Runtime.CompilerServices;
using ControlR.Libraries.TestingUtilities;
using ControlR.Web.Server.Hubs;
using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.AspNetCore.Components;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// Creates <see cref="TestApp"/> for service-only integration/functional tests.
/// Use <see cref="TestWebServerBuilder"/> for full end-to-end tests involving HTTP requests.
/// </summary>
internal static class TestAppBuilder
{
  public static async Task<TestApp> CreateTestApp(
    ITestOutputHelper testOutput,
    Dictionary<string, string?>? extraConfiguration = null,
    [CallerMemberName] string testDatabaseName = "",
    bool useInMemoryDatabase = true,
    bool applyMigrations = true,
    Action<ILoggingBuilder>? configureLogging = null,
    bool recordHubStreamSessions = false)
  {
    var timeProvider = new FakeTimeProvider(DateTimeOffset.Now);
    // The GUID leads because PostgreSQL truncates identifiers at 63 bytes, so a trailing GUID
    // disappears under a long test name and theory cases land in one database.
    var uniqueDatabaseName = $"{Guid.NewGuid()}-{testDatabaseName}";
    string? appConnectionString = null;

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
      EnvironmentName = "Testing",
    });

    if (useInMemoryDatabase)
    {
      _ = builder.Configuration.AddInMemoryCollection(
      [
        new KeyValuePair<string, string?>("AppOptions:UseInMemoryDatabase", $"{useInMemoryDatabase}"),
        new KeyValuePair<string, string?>("AppOptions:InMemoryDatabaseName", uniqueDatabaseName),
      ]);
    }
    else
    {
      var connectionInfo = await PostgresTestContainer.GetConnectionInfo();
      string databaseName;
      if (applyMigrations)
      {
        await PostgresTemplateDatabase.EnsureTemplate();
        databaseName = await PostgresTestContainer.CreateDatabase(
          uniqueDatabaseName,
          PostgresTemplateDatabase.TemplateDatabaseName);
      }
      else
      {
        databaseName = await PostgresTestContainer.CreateDatabase(uniqueDatabaseName);
      }

      appConnectionString = connectionInfo.GetAppConnectionString(databaseName);
      _ = builder.Configuration.AddInMemoryCollection(
      [
        new KeyValuePair<string, string?>("AppOptions:UseInMemoryDatabase", $"{useInMemoryDatabase}"),
        new KeyValuePair<string, string?>("AppOptions:InMemoryDatabaseName", string.Empty),
        new KeyValuePair<string, string?>("POSTGRES_USER", connectionInfo.Username),
        new KeyValuePair<string, string?>("POSTGRES_PASSWORD", connectionInfo.Password),
        new KeyValuePair<string, string?>("POSTGRES_HOST", connectionInfo.Host),
        new KeyValuePair<string, string?>("POSTGRES_PORT", $"{connectionInfo.Port}"),
        new KeyValuePair<string, string?>("POSTGRES_DB", databaseName)
      ]);
    }

    if (extraConfiguration is not null)
    {
      builder.Configuration.AddInMemoryCollection(extraConfiguration);
    }

    _ = await builder.AddControlrServer(false);

    _ = builder.Services.ReplaceImplementation<NavigationManager, FakeNavigationManager>(ServiceLifetime.Scoped);

    if (recordHubStreamSessions)
    {
      _ = builder.Services.ReplaceImplementation<IHubStreamStore, RecordingHubStreamStore>(ServiceLifetime.Singleton);
    }

    _ = builder.Services.ReplaceSingleton<TimeProvider, FakeTimeProvider>(timeProvider);
    _ = builder.Logging.ClearProviders();
    _ = builder.Logging.AddProvider(new XunitLoggerProvider(testOutput));
    if (configureLogging is not null)
    {
      configureLogging(builder.Logging);
    }

    var app = builder.Build();
    if (useInMemoryDatabase)
    {
      await app.EnsureDatabaseCreated();
    }
    else if (applyMigrations)
    {
      await app.ApplyMigrations();
    }

    return new TestApp(timeProvider, app, appConnectionString);
  }
}