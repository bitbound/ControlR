using Testcontainers.PostgreSql;

namespace ControlR.Web.Server.UITests;

internal sealed class UiTestDatabaseSession : IAsyncDisposable
{
  private readonly PostgreSqlContainer _container;

  private UiTestDatabaseSession(
    PostgreSqlContainer container,
    string databaseName,
    string host,
    int port,
    string username,
    string password)
  {
    _container = container;
    DatabaseName = databaseName;
    Host = host;
    Port = port;
    Username = username;
    Password = password;
  }

  public string DatabaseName { get; }

  public string Host { get; }

  public string Password { get; }

  public int Port { get; }

  public string Username { get; }

  public static async Task<UiTestDatabaseSession> Create()
  {
    var databaseName = $"controlr_ui_{Guid.NewGuid():N}";
    var container = new PostgreSqlBuilder("postgres:18-alpine")
      .WithUsername("postgres")
      .WithPassword("password")
      .WithDatabase(databaseName)
      .WithCleanUp(true)
      .Build();

    await container.StartAsync();

    return new UiTestDatabaseSession(
      container,
      databaseName,
      container.Hostname,
      container.GetMappedPublicPort(5432),
      "postgres",
      "password");
  }

  public async ValueTask DisposeAsync()
  {
    await _container.DisposeAsync();
  }
}
