using System.Net;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Options;
using ControlR.Web.Server.Services;
using ControlR.Web.Server.Services.WebRtc;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The ICE server endpoint and the provider behind it. The minted credential is pinned to vectors
/// from an independent HMAC-SHA1 implementation. The Cloudflare wire shape is pinned in
/// <see cref="CloudflareTurnApiTests"/>.
/// </summary>
public class IceServersV1ControllerTests(ITestOutputHelper testOutput)
{
  private static readonly DateTimeOffset _fixedNow = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task GetIceServers_WhenAStaticServerCarriesNoUrls_OmitsIt()
  {
    var provider = CreateProvider(
        new WebRtcOptions
        {
          IceServers =
          [
            new StaticIceServerOptions { Urls = [] },
            new StaticIceServerOptions { Urls = ["stun:stun.example.org:3478"] },
          ],
        });

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    Assert.Equal(["stun:stun.example.org:3478"], Assert.Single(servers).Urls);
  }

  [Fact]
  public async Task GetIceServers_WhenCloudflareAnswersWithNoServers_FallsThroughToTheMintedCredential()
  {
    var cloudflare = new Mock<ICloudflareTurnApi>();
    cloudflare
        .Setup(c => c.GenerateIceServersAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync([]);

    var provider = CreateProvider(
        new WebRtcOptions
        {
          CloudflareTurnApiToken = "token",
          CloudflareTurnKeyId = "key",
          TurnHost = "turn.example.org",
          TurnSecret = "s3cr3t",
        },
        cloudflare.Object);

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    var server = Assert.Single(servers);
    Assert.Equal("1797640200:controlr", server.Username);
  }

  [Fact]
  public async Task GetIceServers_WhenCloudflareFails_FallsThroughToTheMintedCredential()
  {
    var cloudflare = new Mock<ICloudflareTurnApi>();
    cloudflare
        .Setup(c => c.GenerateIceServersAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
        .ThrowsAsync(new HttpRequestException("boom"));

    var provider = CreateProvider(
        new WebRtcOptions
        {
          CloudflareTurnApiToken = "token",
          CloudflareTurnKeyId = "key",
          TurnHost = "turn.example.org",
          TurnSecret = "s3cr3t",
        },
        cloudflare.Object);

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    var server = Assert.Single(servers);
    Assert.Equal("1797640200:controlr", server.Username);
  }

  [Fact]
  public async Task GetIceServers_WhenCloudflareIsConfigured_UsesTheCloudflareServers()
  {
    var cloudflare = new Mock<ICloudflareTurnApi>();
    cloudflare
        .Setup(c => c.GenerateIceServersAsync("key", "token", TimeSpan.FromHours(1), It.IsAny<CancellationToken>()))
        .ReturnsAsync([new IceServerInfo(["turn:turn.cloudflare.com:3478?transport=udp"], "u", "c")]);

    var provider = CreateProvider(
        new WebRtcOptions
        {
          CloudflareTurnApiToken = "token",
          CloudflareTurnKeyId = "key",
          CloudflareTurnTtl = TimeSpan.FromHours(1),
          TurnSecret = "unused",
        },
        cloudflare.Object);

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    var server = Assert.Single(servers);
    Assert.Equal("c", server.Credential);
  }

  [Fact]
  public async Task GetIceServers_WhenNoProviderIsConfigured_ReturnsEmpty()
  {
    var provider = CreateProvider(new WebRtcOptions());

    Assert.Empty(await provider.GetIceServers(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task GetIceServers_WhenThePublicBaseUrlIsTheOnlyHostSource_TakesTheHostFromIt()
  {
    var provider = CreateProvider(
        new WebRtcOptions { TurnSecret = "s3cr3t" },
        publicBaseUrl: "https://ce.example.org:8443");

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    Assert.Equal(["turn:ce.example.org:3478"], Assert.Single(servers).Urls);
  }

  [Fact]
  public async Task GetIceServers_WhenTheTurnCredentialLifetimeIsUnusable_FallsBackToTheStaticServers()
  {
    var provider = CreateProvider(
        new WebRtcOptions
        {
          TurnHost = "turn.example.org",
          TurnSecret = "s3cr3t",
          TurnCredentialLifetime = TimeSpan.Zero,
          IceServers = [new StaticIceServerOptions { Urls = ["stun:stun.example.org:3478"] }],
        });

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    Assert.Equal(["stun:stun.example.org:3478"], Assert.Single(servers).Urls);
  }

  [Fact]
  public async Task GetIceServers_WhenTheTurnHostIsMalformed_FallsBackToTheStaticServers()
  {
    var provider = CreateProvider(
        new WebRtcOptions
        {
          TurnHost = "turn exam ple",
          TurnSecret = "s3cr3t",
          IceServers = [new StaticIceServerOptions { Urls = ["stun:stun.example.org:3478"] }],
        });

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    Assert.Equal(["stun:stun.example.org:3478"], Assert.Single(servers).Urls);
  }

  [Fact]
  public async Task GetIceServers_WhenTheTurnHostIsSet_MintsAgainstTheFixedClock()
  {
    var provider = CreateProvider(
        new WebRtcOptions { TurnHost = "turn.example.org", TurnSecret = "s3cr3t" });

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    var server = Assert.Single(servers);
    Assert.Equal(["turn:turn.example.org:3478"], server.Urls);
    Assert.Equal("1797640200:controlr", server.Username);
    Assert.Equal("zAKPPuaQ4a711pgLd/HLBhGV8KQ=", server.Credential);
  }

  [Fact]
  public async Task GetIceServers_WhenTheTurnHostIsUnreachableConfig_FallsBackToTheStaticServers()
  {
    var provider = CreateProvider(
        new WebRtcOptions
        {
          TurnSecret = "s3cr3t",
          IceServers = [new StaticIceServerOptions { Urls = ["stun:stun.example.org:3478"] }],
        },
        publicBaseUrl: null);

    var servers = await provider.GetIceServers(TestContext.Current.CancellationToken);

    Assert.Equal(["stun:stun.example.org:3478"], Assert.Single(servers).Urls);
  }

  [Fact]
  public async Task Get_WhenAnonymous_ReturnsUnauthorized()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    using var httpClient = await testServer.GetHttpClient();

    var response = await httpClient.GetAsync(HttpConstants.V1.IceServersEndpoint, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  [Fact]
  public async Task Get_WhenTheProviderAnswers_MapsTheServersToTheResponse()
  {
    var provider = new Mock<IIceServerProvider>();
    provider
        .Setup(p => p.GetIceServers(It.IsAny<CancellationToken>()))
        .ReturnsAsync([new IceServerInfo(["turn:example.org:3478"], "user", "secret")]);

    var result = await new IceServersController(provider.Object).Get(TestContext.Current.CancellationToken);

    var response = Assert.IsType<IceServersResponseDto>(result.Value);
    var server = Assert.Single(response.Items);
    Assert.Equal(["turn:example.org:3478"], server.Urls);
    Assert.Equal("user", server.Username);
    Assert.Equal("secret", server.Credential);
  }

  private static IceServerProvider CreateProvider(
      WebRtcOptions options,
      ICloudflareTurnApi? cloudflare = null,
      string? publicBaseUrl = null)
  {
    var optionsMonitor = new Mock<IOptionsMonitor<WebRtcOptions>>();
    optionsMonitor.Setup(m => m.CurrentValue).Returns(options);

    var publicUrlProvider = new Mock<IPublicUrlProvider>();
    publicUrlProvider.Setup(p => p.TryGetBaseUrl()).Returns(publicBaseUrl);

    return new IceServerProvider(
        optionsMonitor.Object,
        cloudflare ?? Mock.Of<ICloudflareTurnApi>(),
        publicUrlProvider.Object,
        new FrozenTimeProvider(_fixedNow),
        NullLogger<IceServerProvider>.Instance);
  }

  private sealed class FrozenTimeProvider(DateTimeOffset now) : TimeProvider
  {
    public override DateTimeOffset GetUtcNow() => now;
  }
}
