using ControlR.Agent.Common.Services.Scripts;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   The worker frees a run id even when the handler throws, holds the device to two scripts at once,
///   pulls again after a job completes so rows declined as schedule-busy are not stranded, and refuses
///   a declined run id so pulls cannot re-admit it.
/// </summary>
public class ScriptDispatchWorkerTests
{
  [Fact]
  public async Task Drain_NeverRunsMoreThanTwoJobsAtOnce()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System, Mock.Of<IScriptRunLedger>());
    var handler = new ConcurrencyHandler();
    var puller = new CountingPuller();
    var worker = new ScriptDispatchWorker(queue, handler, puller, NullLogger<ScriptDispatchWorker>.Instance);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

    await worker.StartAsync(cts.Token);

    var requests = new[] { CreateRequest(), CreateRequest(), CreateRequest() };
    foreach (var request in requests)
    {
      Assert.True(queue.TryAdd(request));
    }

    await handler.TwoRunning.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
    handler.ReleaseAll();
    await handler.AllFinished.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
    await worker.StopAsync(TestContext.Current.CancellationToken);

    Assert.Equal(3, handler.Completed);
    Assert.Equal(2, handler.PeakConcurrent);
  }

  [Fact]
  public async Task Drain_WhenAJobCompletes_PullsTheQueueAgainSoScheduleBusyRowsCanLand()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System, Mock.Of<IScriptRunLedger>());
    var handler = new CountingHandler();
    var first = CreateRequest();

    // Same schedule with a fresh run id admits only if the pull finds the schedule free, pinning Complete before Pull.
    var second = first with { RunId = Guid.NewGuid() };
    var puller = new CountingPuller(queue, second);
    var worker = new ScriptDispatchWorker(queue, handler, puller, NullLogger<ScriptDispatchWorker>.Instance);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

    await worker.StartAsync(cts.Token);

    Assert.True(queue.TryAdd(first));
    await handler.SecondRun.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
    await worker.StopAsync(TestContext.Current.CancellationToken);

    Assert.True(puller.ProbeAccepted);
    Assert.Equal(2, handler.Runs);
  }

  [Fact]
  public async Task Drain_WhenTheHandlerDeclinesTheRun_TheQueueRefusesItSoPullsCannotReAdmitIt()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System, Mock.Of<IScriptRunLedger>());
    var handler = new DecliningHandler();
    var request = CreateRequest();
    var puller = new CountingPuller(queue, request);
    var worker = new ScriptDispatchWorker(queue, handler, puller, NullLogger<ScriptDispatchWorker>.Instance);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

    await worker.StartAsync(cts.Token);

    Assert.True(queue.TryAdd(request));
    await puller.FirstPull.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
    await worker.StopAsync(TestContext.Current.CancellationToken);

    Assert.False(puller.ProbeAccepted);
    Assert.Equal(1, handler.Runs);
  }

  [Fact]
  public async Task Drain_WhenTheHandlerThrows_FreesTheRunIdSoTheScheduleCanRunAgain()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System, Mock.Of<IScriptRunLedger>());
    var handler = new ThrowingHandler();
    var puller = new CountingPuller();
    var worker = new ScriptDispatchWorker(queue, handler, puller, NullLogger<ScriptDispatchWorker>.Instance);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var request = CreateRequest();

    await worker.StartAsync(cts.Token);

    Assert.True(queue.TryAdd(request));
    await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
    handler.AllowFailure();

    // Stopping joins the drain loop, and the loop only ends after its finally block ran. Asserting here
    // instead of mid-loop is what keeps the wait a join rather than a poll.
    await worker.StopAsync(TestContext.Current.CancellationToken);

    Assert.True(queue.TryAdd(request));
  }

  private static ScriptDispatchRequestDto CreateRequest()
  {
    return new ScriptDispatchRequestDto(
      Guid.NewGuid(),
      Guid.NewGuid(),
      "Write-Host 'hi'",
      TimeSpan.FromMinutes(1),
      TimeSpan.FromMinutes(1));
  }

  private sealed class ConcurrencyHandler : IScriptDispatchHandler
  {
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _active;
    private int _completed;

    public TaskCompletionSource AllFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Completed => _completed;
    public int PeakConcurrent { get; private set; }
    public TaskCompletionSource TwoRunning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<bool> Handle(ScriptJob job, CancellationToken cancellationToken)
    {
      var live = Interlocked.Increment(ref _active);
      PeakConcurrent = Math.Max(PeakConcurrent, live);
      if (live >= 2)
      {
        TwoRunning.TrySetResult();
      }

      await _release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
      _ = Interlocked.Decrement(ref _active);

      if (Interlocked.Increment(ref _completed) == 3)
      {
        AllFinished.TrySetResult();
      }

      return true;
    }

    public void ReleaseAll() => _release.TrySetResult();
  }

  private sealed class CountingHandler : IScriptDispatchHandler
  {
    private int _runs;

    public int Runs => Volatile.Read(ref _runs);
    public TaskCompletionSource SecondRun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<bool> Handle(ScriptJob job, CancellationToken cancellationToken)
    {
      if (Interlocked.Increment(ref _runs) == 2)
      {
        SecondRun.TrySetResult();
      }

      return Task.FromResult(true);
    }
  }

  private sealed class CountingPuller : IScriptDispatchPuller
  {
    private readonly IScriptDispatchQueue? _probeQueue;
    private readonly ScriptDispatchRequestDto? _probeRequest;

    private int _count;
    private bool? _probeAccepted;

    public CountingPuller(IScriptDispatchQueue? probeQueue = null, ScriptDispatchRequestDto? probeRequest = null)
    {
      _probeQueue = probeQueue;
      _probeRequest = probeRequest;
    }

    public int Count => Volatile.Read(ref _count);
    public TaskCompletionSource FirstPull { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool ProbeAccepted => _probeAccepted ?? throw new InvalidOperationException("The puller was built without a probe.");

    public Task Pull(CancellationToken cancellationToken)
    {
      var pullNumber = Interlocked.Increment(ref _count);
      if (pullNumber == 1 && _probeQueue is not null && _probeRequest is not null)
      {
        _probeAccepted = _probeQueue.TryAdd(_probeRequest);
      }

      FirstPull.TrySetResult();
      return Task.CompletedTask;
    }
  }

  private sealed class DecliningHandler : IScriptDispatchHandler
  {
    private int _runs;

    public int Runs => Volatile.Read(ref _runs);

    public Task<bool> Handle(ScriptJob job, CancellationToken cancellationToken)
    {
      _ = Interlocked.Increment(ref _runs);
      return Task.FromResult(false);
    }
  }

  private sealed class ThrowingHandler : IScriptDispatchHandler
  {
    private readonly TaskCompletionSource _allowed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void AllowFailure() => _allowed.TrySetResult();

    public async Task<bool> Handle(ScriptJob job, CancellationToken cancellationToken)
    {
      Entered.TrySetResult();
      await _allowed.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
      throw new InvalidOperationException("The script host failed.");
    }
  }
}
