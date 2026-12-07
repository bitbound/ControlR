using System.Net;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.ApiClient;
using ControlR.ApiClient.Interfaces.Agent;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   A successful pull queues every returned dispatch. A failed pull retries a bounded number of
///   times so an idle device recovers without another trigger, but it stops at the budget, queues
///   nothing on failure, and skips retries while work is queued or the token is cancelled.
/// </summary>
public class ScriptDispatchPullerTests
{
  [Fact]
  public async Task Pull_WhenCancelledDuringShutdown_ReturnsWithoutRetrying()
  {
    using var cts = new CancellationTokenSource();
    var attempts = NewAttemptSignals(1);

    // ControlrApi turns a cancelled token into this failed result rather than throwing.
    var (api, dispatches) = CreateFailingApi(attempts, (_) =>
    {
      cts.Cancel();
      return new ApiResult<ScriptDispatchesResponseDto>(
        null, false, HttpStatusCode.RequestTimeout, "The operation was canceled by the caller.");
    });
    var queue = new Mock<IScriptDispatchQueue>();
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, time);
    await puller.Pull(cts.Token).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    dispatches.Verify(x => x.GetPendingDispatches(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Fact]
  public async Task Pull_WhenCancelledMidBackoff_ReturnsWithoutThrowing()
  {
    using var cts = new CancellationTokenSource();
    var attempts = NewAttemptSignals(1);
    var (api, dispatches) = CreateFailingApi(attempts, (_) => new ApiResult<ScriptDispatchesResponseDto>(
      null, false, HttpStatusCode.RequestTimeout, "The connection dropped."));
    var queue = new Mock<IScriptDispatchQueue>();
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, time);
    var pull = puller.Pull(cts.Token);
    await attempts[0].Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    cts.Cancel();
    await pull.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    dispatches.Verify(x => x.GetPendingDispatches(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Fact]
  public async Task Pull_WhenEveryAttemptFails_DoesNotThrowOrQueue()
  {
    var attempts = NewAttemptSignals(3);
    var (api, dispatches) = CreateFailingApi(attempts, (_) => throw new HttpRequestException("The connection dropped."));
    var queue = new Mock<IScriptDispatchQueue>();
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, time);
    var pull = puller.Pull(TestContext.Current.CancellationToken);
    await PumpUntilAsync(attempts[2].Task, time);
    await pull.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    dispatches.Verify(x => x.GetPendingDispatches(It.IsAny<CancellationToken>()), Times.Exactly(3));
    queue.Verify(x => x.TryAdd(It.IsAny<ScriptDispatchRequestDto>()), Times.Never);
  }

  [Fact]
  public async Task Pull_WhenTheApiRefuses_QueuesNothing()
  {
    var attempts = NewAttemptSignals(3);
    var (api, _) = CreateFailingApi(attempts, (_) => new ApiResult<ScriptDispatchesResponseDto>(
      new ScriptDispatchesResponseDto([CreateDispatch()]), false, HttpStatusCode.Unauthorized, "The request signature was rejected."));
    var queue = new Mock<IScriptDispatchQueue>();
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, time);
    var pull = puller.Pull(TestContext.Current.CancellationToken);
    await PumpUntilAsync(attempts[2].Task, time);
    await pull.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    queue.Verify(x => x.TryAdd(It.IsAny<ScriptDispatchRequestDto>()), Times.Never);
  }

  [Fact]
  public async Task Pull_WhenTheFirstPullFailsTransiently_RetriesAndQueues()
  {
    var dispatch = CreateDispatch();
    var attempts = NewAttemptSignals(2);
    var (api, dispatches) = CreateFailingApi(attempts, (attempt) =>
      attempt == 0
        ? throw new HttpRequestException("The connection dropped.")
        : new ApiResult<ScriptDispatchesResponseDto>(
          new ScriptDispatchesResponseDto([dispatch]), true, HttpStatusCode.OK));
    var queue = new Mock<IScriptDispatchQueue>();
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, time);
    var pull = puller.Pull(TestContext.Current.CancellationToken);
    await PumpUntilAsync(attempts[1].Task, time);
    await pull.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    queue.Verify(x => x.TryAdd(dispatch), Times.Once);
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

    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, TimeProvider.System);
    await puller.Pull(TestContext.Current.CancellationToken);

    queue.Verify(x => x.TryAdd(dispatches[0]), Times.Once);
    queue.Verify(x => x.TryAdd(dispatches[1]), Times.Once);
  }

  [Fact]
  public async Task Pull_WhenWorkIsQueued_StopsAfterTheFirstFailure()
  {
    var attempts = NewAttemptSignals(1);
    var (api, dispatches) = CreateFailingApi(attempts, (_) => throw new HttpRequestException("The connection dropped."));
    var queue = new Mock<IScriptDispatchQueue>();
    queue.Setup(x => x.HasPending).Returns(true);
    var time = new FakeTimeProvider(DateTimeOffset.UtcNow);

    // The queued job's cutoff ages while a worker parks in retries, so the failure must not delay it.
    var puller = new ScriptDispatchPuller(api.Object, queue.Object, NullLogger<ScriptDispatchPuller>.Instance, time);
    await puller.Pull(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    dispatches.Verify(x => x.GetPendingDispatches(It.IsAny<CancellationToken>()), Times.Once);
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

  private static (Mock<IControlrApi> Api, Mock<IAgentScriptDispatchApi> Dispatches) CreateFailingApi(
    TaskCompletionSource[] attempts,
    Func<int, ApiResult<ScriptDispatchesResponseDto>> respond)
  {
    var attempt = 0;
    var dispatches = new Mock<IAgentScriptDispatchApi>();
    dispatches
      .Setup(x => x.GetPendingDispatches(It.IsAny<CancellationToken>()))
      .ReturnsAsync(() =>
      {
        attempts[attempt].TrySetResult();
        return respond(attempt++);
      });

    var api = new Mock<IControlrApi>();
    api.Setup(x => x.Agent.ScriptDispatches).Returns(dispatches.Object);
    return (api, dispatches);
  }

  private static TaskCompletionSource[] NewAttemptSignals(int count)
  {
    return Enumerable
      .Range(0, count)
      .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
      .ToArray();
  }

  private static async Task PumpUntilAsync(Task target, FakeTimeProvider time)
  {
    // The fake clock only steps while waiting for the attempt the puller must reach next. The
    // wall-clock cap is a hang guard for regressions, not part of what the assertions pin.
    var deadline = DateTime.UtcNow.AddSeconds(10);
    while (!target.IsCompleted && DateTime.UtcNow < deadline)
    {
      time.Advance(TimeSpan.FromSeconds(1));
      await Task.Delay(25);
    }

    await target.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
  }
}
