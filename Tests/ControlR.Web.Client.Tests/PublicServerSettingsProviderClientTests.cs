using System.Net;
using ControlR.ApiClient;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicServerSettings;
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
    var (api, settingsApi, logger) = NewMocks();
    var provider = new PublicServerSettingsProviderClient(api.Object, logger.Object);

    // Held open so the second caller genuinely arrives while the first read is still in flight. An
    // already-completed result lets the first call finish before the second starts, which hides
    // whether concurrent callers share the read at all.
    var inFlight = new TaskCompletionSource<ApiResult<PublicServerSettingsDto>>();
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
    var (api, settingsApi, logger) = NewMocks();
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

  private static ApiResult<PublicServerSettingsDto> Failed() =>
    ApiResult.Fail<PublicServerSettingsDto>("settings unavailable", HttpStatusCode.InternalServerError);

  private static (Mock<IControlrApi> Api, Mock<IPublicServerSettingsApi> SettingsApi, Mock<ILogger<PublicServerSettingsProviderClient>> Logger) NewMocks()
  {
    var settingsApi = new Mock<IPublicServerSettingsApi>();
    var v1Api = new Mock<IControlrV1Api>();
    v1Api.Setup(x => x.PublicServerSettings).Returns(settingsApi.Object);
    var api = new Mock<IControlrApi>();
    api.Setup(x => x.V1).Returns(v1Api.Object);
    return (api, settingsApi, new Mock<ILogger<PublicServerSettingsProviderClient>>());
  }

  private static ApiResult<PublicServerSettingsDto> Vouched() =>
    new(
      new PublicServerSettingsDto(
        IsPublicRegistrationEnabled: false,
        IsLocalRegistrationEnabled: false,
        IsSsoEnabled: true,
        DisableDesktopPreview: false,
        PublicBaseUrl: "https://controlr.example.com"),
      true,
      HttpStatusCode.OK);
}
