using System.Net;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   A successful pull queues every returned dispatch, and a refused or failed pull queues nothing and
///   does not throw, so a reconnect is never broken by the repair path.
/// </summary>
public class ScriptDispatchPullerTests
{
  [Fact]
  public async Task Pull_WhenTheApiRefuses_QueuesNothing()
  {
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    api.Setup(x => x.Agent.ScriptDispatches.GetPendingDispatches(It.IsAny<CancellationToken>()))
      .ReturnsAsync(new ApiResult<ScriptDispatchesResponseDto>(
        null, false, HttpStatusCode.Unauthorized, "The request signature was rejected."));
    var queue = new Mock<IScriptDispatchQueue>();

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance);
    await puller.Pull(TestContext.Current.CancellationToken);

    queue.Verify(x => x.TryAdd(It.IsAny<ScriptDispatchRequestDto>()), Times.Never);
  }

  [Fact]
  public async Task Pull_WhenTheApiThrows_DoesNotThrowOrQueue()
  {
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    api.Setup(x => x.Agent.ScriptDispatches.GetPendingDispatches(It.IsAny<CancellationToken>()))
      .ThrowsAsync(new HttpRequestException("The connection dropped."));
    var queue = new Mock<IScriptDispatchQueue>();

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance);
    await puller.Pull(TestContext.Current.CancellationToken);

    queue.Verify(x => x.TryAdd(It.IsAny<ScriptDispatchRequestDto>()), Times.Never);
  }

  [Fact]
  public async Task Pull_WhenTheServerReturnsDispatches_QueuesEachOne()
  {
    var dispatches = new[] { CreateDispatch(), CreateDispatch() };
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    api.Setup(x => x.Agent.ScriptDispatches.GetPendingDispatches(It.IsAny<CancellationToken>()))
      .ReturnsAsync(new ApiResult<ScriptDispatchesResponseDto>(
        new ScriptDispatchesResponseDto(dispatches), true, HttpStatusCode.OK));
    var queue = new Mock<IScriptDispatchQueue>();

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance);
    await puller.Pull(TestContext.Current.CancellationToken);

    queue.Verify(x => x.TryAdd(dispatches[0]), Times.Once);
    queue.Verify(x => x.TryAdd(dispatches[1]), Times.Once);
  }

  private static ScriptDispatchRequestDto CreateDispatch()
  {
    return new ScriptDispatchRequestDto(
      Guid.NewGuid(),
      Guid.NewGuid(),
      "Write-Host 'hi'",
      TimeSpan.FromMinutes(5),
      TimeSpan.FromMinutes(5));
  }
}
