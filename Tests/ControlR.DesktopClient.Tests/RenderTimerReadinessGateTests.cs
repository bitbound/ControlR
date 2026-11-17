using System.Diagnostics;
using ControlR.DesktopClient.Common.Services;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.DesktopClient.Tests;

public class RenderTimerReadinessGateTests
{
  private const int DrainTimeoutSeconds = 30;

  [Fact]
  public async Task WaitUntilReadyAsync_ReturnsAtOnce_WhenTheTimerCanBeCreatedImmediately()
  {
    var probe = new StubProbe(readyAfterAttempts: 1);

    var outcome = await CreateGate(probe, new FakeTimeProvider())
      .WaitUntilReadyAsync(cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(outcome.Ready);
    Assert.Equal(1, outcome.Attempts);
    Assert.Equal(1, probe.CallCount);
    Assert.Equal(TimeSpan.Zero, outcome.Elapsed);
  }

  [Fact]
  public async Task WaitUntilReadyAsync_KeepsAskingUntilTheProbeStopsFailing()
  {
    var probe = new StubProbe(readyAfterAttempts: 3);
    var time = new FakeTimeProvider();

    var outcome = await DrainAsync(
      CreateGate(probe, time).WaitUntilReadyAsync(cancellationToken: TestContext.Current.CancellationToken),
      time,
      TimeSpan.FromMilliseconds(500));

    Assert.True(outcome.Ready);
    Assert.Equal(3, outcome.Attempts);
    Assert.Equal(3, probe.CallCount);
  }

  [Fact]
  public async Task WaitUntilReadyAsync_DoublesTheDelayUpToTheCeiling_AndNumbersAttemptsFromOne()
  {
    var probe = new StubProbe(readyAfterAttempts: 6);
    var time = new FakeTimeProvider();
    var waits = new List<(TimeSpan Delay, int Attempt)>();

    var outcome = await DrainAsync(
      CreateGate(probe, time, initialDelay: TimeSpan.FromMilliseconds(100), maxDelay: TimeSpan.FromMilliseconds(800))
        .WaitUntilReadyAsync((delay, attempt) => waits.Add((delay, attempt)), TestContext.Current.CancellationToken),
      time,
      TimeSpan.FromMilliseconds(50));

    Assert.True(outcome.Ready);
    Assert.Equal(6, outcome.Attempts);
    Assert.Equal(
      new[] { 100, 200, 400, 800, 800 }.Select(x => TimeSpan.FromMilliseconds(x)),
      waits.Select(x => x.Delay));
    Assert.Equal(new[] { 1, 2, 3, 4, 5 }, waits.Select(x => x.Attempt));
  }

  [Fact]
  public async Task WaitUntilReadyAsync_ReportsNotReady_OnceTheWaitLimitIsReached()
  {
    var probe = new StubProbe(readyAfterAttempts: int.MaxValue);
    var time = new FakeTimeProvider();

    var outcome = await DrainAsync(
      CreateGate(
          probe,
          time,
          initialDelay: TimeSpan.FromMilliseconds(100),
          maxDelay: TimeSpan.FromMilliseconds(200),
          maxWait: TimeSpan.FromSeconds(2))
        .WaitUntilReadyAsync(cancellationToken: TestContext.Current.CancellationToken),
      time,
      TimeSpan.FromMilliseconds(100));

    Assert.False(outcome.Ready);
    Assert.True(outcome.Attempts > 1, $"Expected repeated probing, got {outcome.Attempts} attempt(s).");
    Assert.True(outcome.Elapsed >= TimeSpan.FromSeconds(2), $"Expected at least the wait limit, got {outcome.Elapsed}.");
    Assert.Equal(outcome.Attempts, probe.CallCount);
  }

  private static RenderTimerReadinessGate CreateGate(
    IRenderTimerReadinessProbe probe,
    FakeTimeProvider time,
    TimeSpan? initialDelay = null,
    TimeSpan? maxDelay = null,
    TimeSpan? maxWait = null) =>
    new(
      probe,
      time,
      initialDelay ?? TimeSpan.FromMilliseconds(100),
      maxDelay ?? TimeSpan.FromSeconds(1),
      maxWait ?? TimeSpan.FromSeconds(30));

  /// <summary>
  ///   The gate waits on the fake clock, so the test has to advance it and then let the resumed
  ///   continuations run on the thread pool before the next advance.
  /// </summary>
  private static async Task<RenderTimerReadinessOutcome> DrainAsync(
    Task<RenderTimerReadinessOutcome> pending,
    FakeTimeProvider time,
    TimeSpan step)
  {
    var clock = Stopwatch.StartNew();

    while (!pending.IsCompleted)
    {
      if (clock.Elapsed > TimeSpan.FromSeconds(DrainTimeoutSeconds))
      {
        Assert.Fail($"The gate did not settle within {DrainTimeoutSeconds} seconds.");
      }

      time.Advance(step);
      await Task.Delay(5);
    }

    return await pending;
  }

  private sealed class StubProbe(int readyAfterAttempts) : IRenderTimerReadinessProbe
  {
    public int CallCount { get; private set; }

    public bool IsReady()
    {
      CallCount++;
      return CallCount >= readyAfterAttempts;
    }
  }
}
