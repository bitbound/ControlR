using System.Net;
using System.Text;
using ControlR.Assist.Services;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PublicTenants;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Assist.Tests;

public class AssistTenantListServiceTests
{
  private const string FirstTenantId = "2c7f4a1e-8b3d-4f0a-9c6e-5d21b7a3e944";
  private const string SecondTenantId = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

  [Fact]
  public async Task GetTenantsAsync_CallerCancels_ThrowsInsteadOfReportingAFailure()
  {
    var service = CreateService(new CancelledRequestHandler());
    using var cts = new CancellationTokenSource();

    var pending = service.GetTenantsAsync(new Uri("https://server.example.com"), cts.Token);
    await cts.CancelAsync();

    // A cancelled connect is not an unreachable server, so the failure path must not claim it is.
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
  }

  [Fact]
  public async Task GetTenantsAsync_ResponseBodyIsEmpty_Fails()
  {
    var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.OK));

    var result = await service.GetTenantsAsync(new Uri("https://server.example.com"), CancellationToken.None);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Value);
  }

  [Fact]
  public async Task GetTenantsAsync_ResponseBodyIsNotJson_FailsInsteadOfThrowing()
  {
    var service = CreateService(_ => Payload("<html>Not found</html>", "text/html"));

    var result = await service.GetTenantsAsync(new Uri("https://server.example.com"), CancellationToken.None);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Value);
  }

  [Fact]
  public async Task GetTenantsAsync_ServerAnswersNotFound_FailsInsteadOfThrowing()
  {
    var service = CreateService(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

    var result = await service.GetTenantsAsync(new Uri("https://server.example.com"), CancellationToken.None);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Value);
  }

  [Fact]
  public async Task GetTenantsAsync_ServerOffersNoTenants_SucceedsWithAnEmptyList()
  {
    var service = CreateService(_ => Payload("""{"items":[]}"""));

    var result = await service.GetTenantsAsync(new Uri("https://server.example.com"), CancellationToken.None);

    // A server that offers nothing is reachable and healthy, which is a different thing to tell the
    // user than a server that cannot be reached.
    Assert.True(result.IsSuccess);
    Assert.Empty(result.Value!);
  }

  [Fact]
  public async Task GetTenantsAsync_ServerOffersTenants_ReturnsTheirIdsAndNames()
  {
    // The body is the camelCase shape the server's published contract serves for this endpoint.
    var service = CreateService(_ => Payload($$"""
      {
        "items": [
          { "tenantId": "{{FirstTenantId}}", "name": "Acme" },
          { "tenantId": "{{SecondTenantId}}", "name": null }
        ]
      }
      """));

    var result = await service.GetTenantsAsync(new Uri("https://server.example.com"), CancellationToken.None);

    Assert.True(result.IsSuccess);
    Assert.Equal(
      [
        new PublicTenantDto(Guid.Parse(FirstTenantId), "Acme"),
        new PublicTenantDto(Guid.Parse(SecondTenantId), null)
      ],
      result.Value);
  }

  [Fact]
  public async Task GetTenantsAsync_ServerUnreachable_FailsInsteadOfThrowing()
  {
    var service = CreateService(_ => throw new HttpRequestException("no such host"));

    var result = await service.GetTenantsAsync(new Uri("https://server.example.com"), CancellationToken.None);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Value);
  }

  [Fact]
  public async Task GetTenantsAsync_TrailingSlashOnTheServer_RequestsThePublicTenantPathOnce()
  {
    var handler = new StubHttpMessageHandler(_ => Payload("""{"items":[]}"""));
    var service = CreateService(handler);

    // The saved server Uri carries a trailing slash, so naive concatenation asks for
    // //api/v1/public-tenants and the server answers 404 for a list it does have.
    var result = await service.GetTenantsAsync(new Uri("https://server.example.com/"), CancellationToken.None);

    Assert.True(result.IsSuccess);
    Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
    Assert.Equal("https://server.example.com/api/v1/public-tenants", handler.LastRequest.RequestUri!.ToString());
  }

  private static AssistTenantListService CreateService(
    Func<HttpRequestMessage, HttpResponseMessage> respond) =>
    CreateService(new StubHttpMessageHandler(respond));

  private static AssistTenantListService CreateService(HttpMessageHandler handler) =>
    new(new HttpClient(handler), NullLogger<AssistTenantListService>.Instance);

  private static HttpResponseMessage Payload(string body, string contentType = "application/json") =>
    new(HttpStatusCode.OK)
    {
      Content = new StringContent(body, Encoding.UTF8, contentType)
    };

  /// <summary>
  /// Stands in for a handler that abandons an in-flight request when the caller cancels. A stub that
  /// ignores the token would answer a cancelled request as though the server had replied.
  /// </summary>
  private sealed class CancelledRequestHandler : HttpMessageHandler
  {
    protected override async Task<HttpResponseMessage> SendAsync(
      HttpRequestMessage request,
      CancellationToken cancellationToken)
    {
      await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
      return new HttpResponseMessage(HttpStatusCode.OK);
    }
  }

  private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
    : HttpMessageHandler
  {
    public HttpRequestMessage? LastRequest { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
      HttpRequestMessage request,
      CancellationToken cancellationToken)
    {
      LastRequest = request;
      return Task.FromResult(respond(request));
    }
  }
}
