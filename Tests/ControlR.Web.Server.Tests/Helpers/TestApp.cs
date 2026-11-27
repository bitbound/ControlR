using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace ControlR.Web.Server.Tests.Helpers;

internal class TestApp(
  FakeTimeProvider timeProvider,
  WebApplication webApp,
  string? postgresConnectionString) : IAsyncDisposable
{
  public WebApplication App { get; } = webApp;
  public IServiceProvider Services => App.Services;
  public FakeTimeProvider TimeProvider { get; } = timeProvider;

  /// <summary>
  /// Creates a new service scope for resolving scoped services.
  /// Dispose the returned scope when done.
  /// </summary>
  public IServiceScope CreateScope() => App.Services.CreateScope();

  public async ValueTask DisposeAsync()
  {
    await App.DisposeAsync();

    // Each test gets its own database name, which makes its own Npgsql pool that no other test can reuse.
    // Npgsql keeps a pool's idle connections for 300 seconds by default, longer than a whole suite run, so
    // without this the count only ever rises until the shared container refuses at its connection limit.
    // Only this test's pool is released. ClearAllPools would also flag connections that tests running in
    // parallel still hold, and each of those would pay a reconnect when it returns one.
    if (postgresConnectionString is { } connectionString)
    {
      using var connection = new NpgsqlConnection(connectionString);
      NpgsqlConnection.ClearPool(connection);
    }

    GC.SuppressFinalize(this);
  }
}