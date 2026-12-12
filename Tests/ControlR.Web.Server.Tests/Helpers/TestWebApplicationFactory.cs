namespace ControlR.Web.Server.Tests.Helpers;

// The in-process test server has no network, so a client timeout protects nothing. A finite
// timeout instead fires on requests that are merely slow under CI load and trips TestHost's
// abort path, surfacing as a bogus TaskCanceledException (dotnet/aspnetcore#68105).
internal sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
{
  protected override void ConfigureClient(HttpClient client)
  {
    client.Timeout = Timeout.InfiniteTimeSpan;
    base.ConfigureClient(client);
  }
}
