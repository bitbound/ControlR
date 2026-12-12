using System.Net;
using System.Text;
using ControlR.ApiClient.Tests.Helpers;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.ApiClient.Tests;

/// <summary>
/// The [ApiRoute] attribute is metadata only tests read; the runtime URL is the hand-built string
/// in V1Api.Scripts.MoveScript. If that string's verb or path drifts from the controller route, the
/// contract-sync test stays green while every "Move to folder" in the UI 404s. These pin the actual
/// wire request, including the null-for-root body shape the server reads as "move to the tree root",
/// and the stamped-version body the mover adopts.
/// </summary>
public sealed class ScriptMoveRequestTests
{
  private static readonly Uri _server = new("https://server.test/");

  [Fact]
  public async Task MoveScript_SendsPutToTheFolderRouteWithTenantQueryAndFolderBody()
  {
    var scriptId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    var folderId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    var tenantId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    var handler = new RecordingHttpMessageHandler(_ => MoveResponse());

    var (result, request) = await RunAsync(handler, scriptId, folderId, tenantId);

    Assert.True(result.IsSuccess, result.ToString());
    Assert.Equal(HttpMethod.Put, request.Method);
    Assert.Equal($"/api/v1/scripts/{scriptId}/folder", request.RequestUri!.AbsolutePath);
    Assert.Contains($"tenantId={tenantId}", request.RequestUri.Query);
    Assert.Equal($$"""{"folderId":"{{folderId}}"}""", await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task MoveScript_ToRoot_SerializesFolderIdAsNull()
  {
    var scriptId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    var tenantId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    var handler = new RecordingHttpMessageHandler(_ => MoveResponse());

    var (result, request) = await RunAsync(handler, scriptId, null, tenantId);

    Assert.True(result.IsSuccess, result.ToString());
    Assert.Equal("""{"folderId":null}""", await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }

  private static HttpResponseMessage MoveResponse() =>
    new(HttpStatusCode.OK)
    {
      Content = new StringContent(
        """{"updatedAt":"2026-01-01T00:00:00Z"}""",
        Encoding.UTF8,
        "application/json"),
    };

  private static async Task<(ApiResult<ScriptMoveResponseDto> Result, HttpRequestMessage Request)> RunAsync(
    RecordingHttpMessageHandler handler,
    Guid scriptId,
    Guid? folderId,
    Guid tenantId)
  {
    var options = new ControlrApiClientFactoryOptions
    {
      MaxIdleClientLifetime = null,
      HttpMessageHandlerFactory = () => handler
    };

    var factory = new ControlrApiClientFactory(options, TimeProvider.System, NullLoggerFactory.Instance);
    var client = factory.GetOrCreateClient(Guid.NewGuid().ToString("n"), o => o.BaseUrl = _server);

    var result = await client.V1.Scripts.MoveScript(
      scriptId,
      tenantId,
      new ScriptMoveRequestDto(folderId),
      TestContext.Current.CancellationToken);

    handler.Requests.TryDequeue(out var request);
    return (result, request!);
  }
}