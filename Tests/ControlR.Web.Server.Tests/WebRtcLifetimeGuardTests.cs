using ControlR.Web.Server.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace ControlR.Web.Server.Tests;

// A configured mint lifetime that no relay would honor otherwise surfaces per request as a silent
// fallback to the static servers, which ship empty. The guard rejects it at startup, but only for
// the configuration that actually mints.
public class WebRtcLifetimeGuardTests
{
  [Fact]
  public async Task AddControlrServer_WhenTheMintIsDisabled_IgnoresTheLifetime()
  {
    await BuildServerWithMintAsync(null, "7.00:00:00");
  }

  [Fact]
  public async Task AddControlrServer_WhenTheMintIsEnabledAndTheLifetimeIsInRange_Builds()
  {
    await BuildServerWithMintAsync("s3cr3t", "00:05:00");
  }

  [Theory]
  [InlineData("00:00:00")]
  [InlineData("00:00:30")]
  [InlineData("7.00:00:00")]
  public async Task AddControlrServer_WhenTheMintIsEnabledAndTheLifetimeIsOutsideTheWindow_Throws(string lifetime)
  {
    await Assert.ThrowsAsync<InvalidOperationException>(
        () => BuildServerWithMintAsync("s3cr3t", lifetime));
  }


  // The guard runs before any service registration that needs a database, but the in-memory
  // settings keep the passing cases honest about building the whole method.
  private static async Task BuildServerWithMintAsync(string? turnSecret, string lifetime)
  {
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
      EnvironmentName = "Testing",
    });

    _ = builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
      ["AppOptions:UseInMemoryDatabase"] = "true",
      ["AppOptions:InMemoryDatabaseName"] = $"webrtc-lifetime-guard-{Guid.NewGuid():N}",
      ["WebRtc:TurnCredentialLifetime"] = lifetime,
      ["WebRtc:TurnSecret"] = turnSecret,
    });

    _ = await builder.AddControlrServer(false);
  }
}
