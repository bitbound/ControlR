using System.Diagnostics;
using ControlR.DesktopClient.Mac.RenderReadiness;
using ControlR.Libraries.TestingUtilities;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.DesktopClient.Mac.Tests;

public class RenderTimerReadinessGateTests
{
  private const int DrainTimeoutSeconds = 30;

  [MacOnlyTheory]
  [InlineData(0L)]
  [InlineData(-1L)]
  public void Constructor_RejectsNonPositiveDurations(long ticks)
  {
    var bad = TimeSpan.FromTicks(ticks);
    var probe = new ProbeStub(readyAfterAttempts: 1);
    var time = new FakeTimeProvider();

    Assert.Throws<ArgumentOutOfRangeException>(() => CreateGate(time, initialDelay: bad));
    Assert.Throws<ArgumentOutOfRangeException>(() => CreateGate(time, maxDelay: bad));
    Assert.Throws<ArgumentOutOfRangeException>(() => CreateGate(time, maxWait: bad));
    Assert.Equal(0, probe.Calls);
  }

  [MacOnlyFact]
  public async Task WaitUntilReady_DoublesTheDelayUpToTheCeiling_AndNumbersAttemptsFromOne()
  {
    var probe = new ProbeStub(readyAfterAttempts: 6);
    var time = new FakeTimeProvider();
    var waits = new List<(TimeSpan Delay, int Attempt)>();

    var outcome = await DrainAsync(
      CreateGate(time, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(800))
        .WaitUntilReady(probe.IsReady, (delay, attempt) => waits.Add((delay, attempt)), TestContext.Current.CancellationToken),
      time,
      TimeSpan.FromMilliseconds(50));

    Assert.True(outcome.Ready);
    Assert.Equal(6, outcome.Attempts);
    Assert.Equal(
      new[] { 100, 200, 400, 800, 800 }.Select(x => TimeSpan.FromMilliseconds(x)),
      waits.Select(x => x.Delay));
    Assert.Equal(new[] { 1, 2, 3, 4, 5 }, waits.Select(x => x.Attempt));
  }

  [MacOnlyFact]
  public async Task WaitUntilReady_KeepsAskingUntilTheProbeStopsFailing()
  {
    var probe = new ProbeStub(readyAfterAttempts: 3);
    var time = new FakeTimeProvider();

    var outcome = await DrainAsync(
      CreateGate(time).WaitUntilReady(probe.IsReady, cancellationToken: TestContext.Current.CancellationToken),
      time,
      TimeSpan.FromMilliseconds(500));

    Assert.True(outcome.Ready);
    Assert.Equal(3, outcome.Attempts);
    Assert.Equal(3, probe.Calls);
  }

  [MacOnlyFact]
  public async Task WaitUntilReady_ReportsNotReady_OnceTheWaitLimitIsReached()
  {
    var probe = new ProbeStub(readyAfterAttempts: int.MaxValue);
    var time = new FakeTimeProvider();

    var outcome = await DrainAsync(
      CreateGate(time, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(2))
        .WaitUntilReady(probe.IsReady, cancellationToken: TestContext.Current.CancellationToken),
      time,
      TimeSpan.FromMilliseconds(100));

    Assert.False(outcome.Ready);
    Assert.True(outcome.Attempts > 1, $"Expected repeated probing, got {outcome.Attempts} attempt(s).");
    Assert.True(outcome.Elapsed >= TimeSpan.FromSeconds(2), $"Expected at least the wait limit, got {outcome.Elapsed}.");
    Assert.Equal(outcome.Attempts, probe.Calls);
  }

  [MacOnlyFact]
  public async Task WaitUntilReady_ReturnsAtOnce_WhenTheTimerCanBeCreatedImmediately()
  {
    var probe = new ProbeStub(readyAfterAttempts: 1);

    var outcome = await CreateGate(new FakeTimeProvider())
      .WaitUntilReady(probe.IsReady, cancellationToken: TestContext.Current.CancellationToken);

    Assert.True(outcome.Ready);
    Assert.Equal(1, outcome.Attempts);
    Assert.Equal(1, probe.Calls);
    Assert.Equal(TimeSpan.Zero, outcome.Elapsed);
  }

  private static RenderTimerReadinessGate CreateGate(
    FakeTimeProvider time,
    TimeSpan? initialDelay = null,
    TimeSpan? maxDelay = null,
    TimeSpan? maxWait = null) =>
    new(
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

  private sealed class ProbeStub(int readyAfterAttempts)
  {
    public int Calls { get; private set; }

    public Func<bool> IsReady => () => ++Calls >= readyAfterAttempts;
  }
}
