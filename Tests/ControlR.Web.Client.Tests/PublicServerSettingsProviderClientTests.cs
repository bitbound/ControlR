using System.Net;
using ControlR.ApiClient;
using ControlR.ApiClient.Interfaces.Internal;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;
using ControlR.Web.Client.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace ControlR.Web.Client.Tests;

public class PublicServerSettingsProviderClientTests
{

  // Cold start asks from NavMenu and from the page in the same render batch. Two requests would let
  // one fail while the other succeeds, leaving the two showing different settings for one circuit.
  [Fact]
  public async Task GetPublicServerSettings_WhenCalledConcurrently_SharesOneRequest()
  {
    var settingsApi = new Mock<IPublicServerSettingsApi>();
    var internalApi = new Mock<IControlrInternalApi>();
    internalApi.Setup(x => x.PublicServerSettings).Returns(settingsApi.Object);
    var api = new Mock<IControlrApi>();
    api.Setup(x => x.Internal).Returns(internalApi.Object);
    var logger = new Mock<ILogger<PublicServerSettingsProviderClient>>();

    var provider = new PublicServerSettingsProviderClient(api.Object, logger.Object);

    // Held open so the second caller genuinely arrives while the first read is still in flight. An
    // already-completed result lets the first call finish before the second starts, which hides
    // whether concurrent callers share the read at all.
    var inFlight = new TaskCompletionSource<ApiResult<PublicServerSettings>>();
    settingsApi
      .Setup(x => x.GetPublicServerSettings(It.IsAny<CancellationToken>()))
      .Returns(inFlight.Task);

    var first = provider.GetPublicServerSettings();
    var second = provider.GetPublicServerSettings();
    Assert.False(first.IsCompleted);

    inFlight.SetResult(Vouched());

    var results = await Task.WhenAll(first, second);

    Assert.All(results, settings => Assert.True(settings.IsSsoEnabled));
    settingsApi.Verify(
      x => x.GetPublicServerSettings(It.IsAny<CancellationToken>()),
      Times.Once);
  }

  // A failed read must not be cached. The next call retries, and only a successful read is stored, so
  // one transient failure cannot pin single sign-on off for the life of the app.
  [Fact]
  public async Task GetPublicServerSettings_WhenFirstFetchFails_RetriesAndCachesOnlyTheSuccess()
  {
    var settingsApi = new Mock<IPublicServerSettingsApi>();
    var internalApi = new Mock<IControlrInternalApi>();
    internalApi.Setup(x => x.PublicServerSettings).Returns(settingsApi.Object);
    var api = new Mock<IControlrApi>();
    api.Setup(x => x.Internal).Returns(internalApi.Object);
    var logger = new Mock<ILogger<PublicServerSettingsProviderClient>>();

    var provider = new PublicServerSettingsProviderClient(api.Object, logger.Object);

    settingsApi
      .SetupSequence(x => x.GetPublicServerSettings(It.IsAny<CancellationToken>()))
      .ReturnsAsync(Failed())
      .ReturnsAsync(Vouched());

    var first = await provider.GetPublicServerSettings();
    Assert.False(first.IsSsoEnabled);

    var second = await provider.GetPublicServerSettings();
    Assert.True(second.IsSsoEnabled);
    Assert.Equal("https://controlr.example.com", second.PublicBaseUrl);

    var third = await provider.GetPublicServerSettings();
    Assert.True(third.IsSsoEnabled);

    settingsApi.Verify(
      x => x.GetPublicServerSettings(It.IsAny<CancellationToken>()),
      Times.Exactly(2));
  }

  private static ApiResult<PublicServerSettings> Failed() =>
    ApiResult.Fail<PublicServerSettings>("settings unavailable", HttpStatusCode.InternalServerError);

  private static ApiResult<PublicServerSettings> Vouched() =>
    new(
      new PublicServerSettings(
        IsPublicRegistrationEnabled: false,
        IsLocalRegistrationEnabled: false,
        IsSsoEnabled: true,
        DisableDesktopPreview: false,
        PublicBaseUrl: "https://controlr.example.com"),
      true,
      HttpStatusCode.OK);
}
