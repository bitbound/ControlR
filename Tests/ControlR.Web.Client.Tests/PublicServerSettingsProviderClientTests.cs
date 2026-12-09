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
