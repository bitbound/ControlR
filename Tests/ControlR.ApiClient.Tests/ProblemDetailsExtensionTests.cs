using System.Net;
using System.Text;
using ControlR.ApiClient.Tests.Helpers;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DeviceFileSystem;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.ApiClient.Tests;

/// <summary>
/// A refusal the caller has to act on rather than read arrives as a ProblemDetails extension. The
/// installer shows the installer key cause to whoever is standing at the machine, so the token has to
/// survive the client turning a failed response into an ApiResult.
/// </summary>
public sealed class ProblemDetailsExtensionTests
{
  private static readonly Uri _server = new("https://server.test/");

  [Fact]
  public async Task ApiCall_WhenTheProblemDetailsBodyCarriesAnExtension_ReportsItOnTheResult()
  {
    var client = CreateClient(
      _ => Refusal("""{"status":403,"detail":"Key has been revoked","rejectionCause":"revoked-auth-blocked"}"""));

    var result = await client.V1.DeviceFileSystem.CreateDeviceDirectory(
      Guid.NewGuid(),
      Guid.NewGuid(),
      new CreateDeviceDirectoryRequestDto("/tmp", "rejection-cause"),
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(
      "revoked-auth-blocked",
      result.Extensions?[ProblemDetailsExtensionKeys.InstallerKeyRejectionCause]);
  }

  [Fact]
  public async Task ApiCall_WhenTheProblemDetailsBodyHasNoExtensions_ReportsNone()
  {
    var client = CreateClient(_ => Refusal("""{"status":403,"detail":"Key has been revoked"}"""));

    var result = await client.V1.DeviceFileSystem.CreateDeviceDirectory(
      Guid.NewGuid(),
      Guid.NewGuid(),
      new CreateDeviceDirectoryRequestDto("/tmp", "rejection-cause"),
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Extensions);
  }

  private static IControlrApi CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responder)
  {
    var options = new ControlrApiClientFactoryOptions
    {
      MaxIdleClientLifetime = null,
      HttpMessageHandlerFactory = () => new RecordingHttpMessageHandler(responder)
    };

    var factory = new ControlrApiClientFactory(options, TimeProvider.System, NullLoggerFactory.Instance);
    return factory.GetOrCreateClient(Guid.NewGuid().ToString("n"), o => o.BaseUrl = _server);
  }

  private static HttpResponseMessage Refusal(string problemDetailsBody) =>
    new(HttpStatusCode.Forbidden)
    {
      Content = new StringContent(problemDetailsBody, Encoding.UTF8, "application/problem+json")
    };
}
