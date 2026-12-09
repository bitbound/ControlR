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

  // This is where the old bug lived: one transient failure was cached and every later caller got the
  // all-false answer for the lifetime of the app, which pinned single sign-on off and sent the device
  // relay URL back to the browser origin.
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
