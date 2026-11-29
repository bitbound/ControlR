using System.Net;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   A spooled result the server refused for good is dropped from the spool. One that failed on a status
///   the server may yet accept stays spooled.
/// </summary>
public class ScriptResultSpoolRetryServiceTests
{
  [Fact]
  public async Task ExecuteAsync_WhenTheServerRefusedTheRun_RemovesItFromTheSpool()
  {
    var result = CreateResult();
    var spool = new Mock<IScriptResultSpool>();
    IReadOnlyList<ScriptResultRequestDto> pending = [result];
    _ = spool.Setup(x => x.LoadPending(It.IsAny<CancellationToken>())).ReturnsAsync(pending);

    var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var api = CreateApi(new ApiResult(false, HttpStatusCode.NotFound, "The run is gone."), drained);

    await RunSinglePassAsync(spool.Object, api.Object, drained.Task);

    spool.Verify(x => x.Remove(result.RunId), Times.Once);
  }

  [Fact]
  public async Task ExecuteAsync_WhenTheUploadFailsWithUnauthorized_KeepsTheResultSpooled()
  {
    var result = CreateResult();
    var spool = new Mock<IScriptResultSpool>();
    IReadOnlyList<ScriptResultRequestDto> pending = [result];
    _ = spool.Setup(x => x.LoadPending(It.IsAny<CancellationToken>())).ReturnsAsync(pending);

    var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var api = CreateApi(new ApiResult(false, HttpStatusCode.Unauthorized, "The request signature was rejected."), drained);

    await RunSinglePassAsync(spool.Object, api.Object, drained.Task);

    spool.Verify(x => x.Remove(It.IsAny<Guid>()), Times.Never);
  }

  private static Mock<IControlrApi> CreateApi(ApiResult response, TaskCompletionSource drained)
  {
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    _ = api
      .Setup(x => x.Agent.ScriptResults.UploadScriptResult(
        It.IsAny<ScriptResultRequestDto>(),
        It.IsAny<CancellationToken>()))
      .Returns((ScriptResultRequestDto _, CancellationToken _) =>
      {
        _ = drained.TrySetResult();
        return Task.FromResult(response);
      });

    return api;
  }

  private static ScriptResultRequestDto CreateResult()
  {
    return new ScriptResultRequestDto(
      Guid.NewGuid(),
      Guid.NewGuid(),
      ScriptRunResultStatus.Succeeded,
      0,
      "ok",
      false,
      string.Empty,
      false);
  }

  private static async Task RunSinglePassAsync(
    IScriptResultSpool spool,
    IControlrApi api,
    Task drained)
  {
    var service = new ScriptResultSpoolRetryService(
      spool,
      api,
      NullLogger<ScriptResultSpoolRetryService>.Instance);

    await service.StartAsync(TestContext.Current.CancellationToken);
    await drained;
    await service.StopAsync(TestContext.Current.CancellationToken);
  }
}
