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

    // Each test has its own database name, so it has its own Npgsql pool that nothing else can reuse.
    // Npgsql keeps idle connections for 300 seconds, longer than a suite run, so without this the count
    // only rises until the shared container refuses at its connection limit. Clearing every pool would
    // also flag connections that tests running in parallel still hold.
    if (postgresConnectionString is { } connectionString)
    {
      using var connection = new NpgsqlConnection(connectionString);
      NpgsqlConnection.ClearPool(connection);
    }

    GC.SuppressFinalize(this);
  }
}