using System.Net;
using System.Text;
using ControlR.Web.Server.Services.WebRtc;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The Cloudflare TURN REST client. The success shape is the one published on
/// developers.cloudflare.com/realtime/turn/generate-credentials.
/// </summary>
public class CloudflareTurnApiTests
{
  [Fact]
  public async Task GenerateIceServersAsync_UsesThePostPathAndBearerTokenOfTheRestApi()
  {
    HttpRequestMessage? captured = null;
    _ = await GenerateAsync("""{ "iceServers": [] }""", onRequest: r => captured = r);

    Assert.NotNull(captured);
    Assert.Equal(HttpMethod.Post, captured!.Method);
    Assert.Equal("/v1/turn/keys/key%20id/credentials/generate-ice-servers", captured.RequestUri!.AbsolutePath);
    Assert.Equal("Bearer tok/en+", captured.Headers.Authorization!.ToString());
  }

  [Fact]
  public async Task GenerateIceServersAsync_WhenTheBodyCarriesNoIceServers_ReturnsEmpty()
  {
    Assert.Empty(await GenerateAsync("""{ }"""));
  }

  [Fact]
  public async Task GenerateIceServersAsync_WhenTheResponseIsAnError_Throws()
  {
    await Assert.ThrowsAsync<HttpRequestException>(
        () => GenerateAsync("""{ "error": "invalid key" }""", HttpStatusCode.Forbidden));
  }

  [Fact]
  public async Task GenerateIceServersAsync_WhenTheResponseIsTheDocumentedShape_ReturnsEveryServer()
  {
    const string json = """
        {
          "iceServers": [
            { "urls": ["stun:stun.cloudflare.com:3478", "stun:stun.cloudflare.com:443"] },
            {
              "urls": ["turn:turn.cloudflare.com:3478?transport=udp", "turns:turn.cloudflare.com:5349?transport=tcp"],
              "username": "1797640200",
              "credential": "cGFzc3dvcmQ="
            }
          ]
        }
        """;

    var servers = await GenerateAsync(json, HttpStatusCode.Created);

    Assert.Equal(2, servers.Count);
    Assert.Equal(2, servers[0].Urls.Count);
    Assert.Null(servers[0].Username);
    Assert.Equal("turn:turn.cloudflare.com:3478?transport=udp", servers[1].Urls[0]);
    Assert.Equal("1797640200", servers[1].Username);
    Assert.Equal("cGFzc3dvcmQ=", servers[1].Credential);
  }

  [Fact]
  public async Task GenerateIceServersAsync_WhenTheTtlIsAboveTheCloudflareCeiling_PostsTheCeiling()
  {
    HttpRequestMessage? captured = null;
    _ = await GenerateAsync("""{ "iceServers": [] }""", HttpStatusCode.Created, TimeSpan.FromDays(30), r => captured = r);

    Assert.NotNull(captured);
    var body = await captured!.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
    Assert.Contains("\"ttl\":172800", body);
  }

  [Fact]
  public async Task GenerateIceServersAsync_WhenTheTtlIsBelowTheCloudflareFloor_PostsTheFloor()
  {
    HttpRequestMessage? captured = null;
    _ = await GenerateAsync("""{ "iceServers": [] }""", HttpStatusCode.Created, TimeSpan.FromSeconds(5), r => captured = r);

    Assert.NotNull(captured);
    var body = await captured!.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
    Assert.Contains("\"ttl\":60", body);
  }

  [Fact]
  public async Task GenerateIceServersAsync_WhenUrlsIsASingleString_AcceptsIt()
  {
    var servers = await GenerateAsync("""{ "iceServers": [ { "urls": "turn:turn.example.org:3478" } ] }""");

    Assert.Equal(["turn:turn.example.org:3478"], Assert.Single(servers).Urls);
  }

  private static async Task<IReadOnlyList<IceServerInfo>> GenerateAsync(
      string json,
      HttpStatusCode status = HttpStatusCode.Created,
      TimeSpan? ttl = null,
      Action<HttpRequestMessage>? onRequest = null)
  {
    var handler = new CapturingHandler(
        request =>
        {
          onRequest?.Invoke(request);
          return new HttpResponseMessage(status)
          {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
          };
        });

    var api = new CloudflareTurnApi(
        new HttpClient(handler) { BaseAddress = new Uri(CloudflareTurnApi.BaseUrl) },
        NullLogger<CloudflareTurnApi>.Instance);

    return await api.GenerateIceServersAsync(
        "key id",
        "tok/en+",
        ttl ?? TimeSpan.FromHours(24),
        TestContext.Current.CancellationToken);
  }

  private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
  {
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond = respond;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      return Task.FromResult(_respond(request));
    }
  }
}
