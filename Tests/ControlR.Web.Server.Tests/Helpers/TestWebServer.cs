using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace ControlR.Web.Server.Tests.Helpers;

internal class TestWebServer(
  FakeTimeProvider timeProvider,
  WebApplicationFactory<Program> factory,
  string? postgresConnectionString) : IDisposable
{
  private HttpClient? _httpClient;

  public WebApplicationFactory<Program> Factory { get; } = factory;
  public IServiceProvider Services => TestServer.Services;
  public TestServer TestServer => Factory.Server;

  public FakeTimeProvider TimeProvider { get; } = timeProvider;

  public void Dispose()
  {
    _httpClient?.Dispose();
    Factory.Dispose();
    TestServer.Dispose();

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

  public async Task<HttpClient> GetHttpClient()
  {
    _httpClient ??= TestServer.CreateClient();
    try
    {
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
      _ = await _httpClient.GetAsync("/health", HttpCompletionOption.ResponseHeadersRead, cts.Token);
    }
    catch
    {
      // Ignore.
    }
    return _httpClient;
  }
}