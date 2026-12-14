using System.Net;
using System.Text;
using ControlR.ApiClient.Tests.Helpers;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.ApiClient.Tests;

/// <summary>
/// The paging and search parameters reach the server only through the hand-built query string in
/// V1Api.InstallerKeys.GetInstallerKeyUsages. The contract-sync test cuts the route at '?', so a
/// misspelled key or a broken escape branch stays green there while the dialog requests the wrong page.
/// </summary>
public sealed class InstallerKeyUsagesRequestTests
{
  private static readonly Uri _server = new("https://server.test/");

  [Fact]
  public async Task GetInstallerKeyUsages_SendsPagingParametersOnTheUsagesRoute()
  {
    var keyId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    var tenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    var handler = new RecordingHttpMessageHandler(_ => UsagesResponse());
    var (result, request) = await RunAsync(handler, keyId, tenantId, page: 2, pageSize: 25, search: null);

    Assert.True(result.IsSuccess, result.ToString());
    Assert.Equal(HttpMethod.Get, request.Method);
    Assert.Equal($"/api/v1/installer-keys/{keyId}/usages", request.RequestUri!.AbsolutePath);
    Assert.Contains($"tenantId={tenantId}", request.RequestUri.Query);
    Assert.Contains("page=2", request.RequestUri.Query);
    Assert.Contains("pageSize=25", request.RequestUri.Query);
    Assert.DoesNotContain("search=", request.RequestUri.Query);
  }

  [Fact]
  public async Task GetInstallerKeyUsages_WhenSearchHasReservedCharacters_EscapesThem()
  {
    var keyId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    var tenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    var handler = new RecordingHttpMessageHandler(_ => UsagesResponse());
    var (result, request) = await RunAsync(handler, keyId, tenantId, page: 0, pageSize: 50, search: "a&b#c+d e");

    Assert.True(result.IsSuccess, result.ToString());

    // Every reserved character has to survive as data rather than splitting the query string.
    Assert.Contains("search=a%26b%23c%2Bd%20e", request.RequestUri!.Query);
  }

  private static async Task<(ApiResult<InstallerKeyUsagesResponseDto> Result, HttpRequestMessage Request)> RunAsync(
    RecordingHttpMessageHandler handler,
    Guid keyId,
    Guid tenantId,
    int page,
    int pageSize,
    string? search)
  {
    var options = new ControlrApiClientFactoryOptions
    {
      MaxIdleClientLifetime = null,
      HttpMessageHandlerFactory = () => handler
    };

    var factory = new ControlrApiClientFactory(options, TimeProvider.System, NullLoggerFactory.Instance);
    var client = factory.GetOrCreateClient(Guid.NewGuid().ToString("n"), o => o.BaseUrl = _server);

    var result = await client.V1.InstallerKeys.GetInstallerKeyUsages(
      keyId,
      tenantId,
      page,
      pageSize,
      search,
      TestContext.Current.CancellationToken);

    handler.Requests.TryDequeue(out var request);
    return (result, request!);
  }

  private static HttpResponseMessage UsagesResponse() =>
    new(HttpStatusCode.OK)
    {
      Content = new StringContent(
        """{"items":[],"historyDays":90,"page":0,"pageSize":50,"totalItems":0}""",
        Encoding.UTF8,
        "application/json"),
    };
}