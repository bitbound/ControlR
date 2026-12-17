using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// A fully migrated database built once per test run and cloned for every ordinary Postgres-backed
/// fixture, so the migration chain replays once instead of once per fixture.
/// </summary>
internal static class PostgresTemplateDatabase
{
  internal const string TemplateDatabaseName = "controlr_tests_template";

  private static readonly SemaphoreSlim _sync = new(1, 1);
  private static bool _isReady;

  public static async Task EnsureTemplate()
  {
    if (_isReady)
    {
      return;
    }

    await _sync.WaitAsync();
    try
    {
      if (_isReady)
      {
        return;
      }

      var connectionInfo = await PostgresTestContainer.GetConnectionInfo();
      await PostgresTestContainer.CreateDatabase(TemplateDatabaseName);

      // The server's own registration builds the model the migrations were written against.
      var builder = WebApplication.CreateBuilder(new WebApplicationOptions
      {
        EnvironmentName = "Testing",
      });

      _ = builder.Configuration.AddInMemoryCollection(
      [
        new KeyValuePair<string, string?>("AppOptions:UseInMemoryDatabase", "false"),
        new KeyValuePair<string, string?>("AppOptions:InMemoryDatabaseName", string.Empty),
        new KeyValuePair<string, string?>("POSTGRES_USER", connectionInfo.Username),
        new KeyValuePair<string, string?>("POSTGRES_PASSWORD", connectionInfo.Password),
        new KeyValuePair<string, string?>("POSTGRES_HOST", connectionInfo.Host),
        new KeyValuePair<string, string?>("POSTGRES_PORT", $"{connectionInfo.Port}"),
        new KeyValuePair<string, string?>("POSTGRES_DB", TemplateDatabaseName)
      ]);

      _ = await builder.AddControlrServer(false);

      var app = builder.Build();
      await app.ApplyMigrations();
      await app.DisposeAsync();

      // Cloning is refused while any session holds the template, and Npgsql pools the migration connection.
      using var connection = new NpgsqlConnection(connectionInfo.GetAppConnectionString(TemplateDatabaseName));
      NpgsqlConnection.ClearPool(connection);

      _isReady = true;
    }
    finally
    {
      _sync.Release();
    }
  }
}
