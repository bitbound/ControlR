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

  public HttpClient CreateClient()
  {
    var client = TestServer.CreateClient();
    // In-process server, no network to protect: a finite timeout only fires on slow-under-load
    // requests and trips TestHost's abort path. Same policy as TestWebApplicationFactory.
    client.Timeout = Timeout.InfiniteTimeSpan;
    return client;
  }

  public void Dispose()
  {
    _httpClient?.Dispose();
    Factory.Dispose();
    TestServer.Dispose();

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

  public async Task<HttpClient> GetHttpClient()
  {
    _httpClient ??= CreateClient();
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