namespace ControlR.DesktopClient.Common.Services;

/// <summary>
///   Reports whether the platform's windowing backend could create a render timer right now.
/// </summary>
public interface IRenderTimerReadinessProbe
{
  bool IsReady();
}

/// <param name="Ready">False only when the wait limit was reached with the probe still failing.</param>
/// <param name="Attempts">How many times the probe was consulted, counting the successful one.</param>
/// <param name="Elapsed">Time spent waiting, measured on the injected <see cref="TimeProvider"/>.</param>
public sealed record RenderTimerReadinessOutcome(bool Ready, int Attempts, TimeSpan Elapsed);

/// <summary>
///   Holds the application at the door until a render timer can actually be created.
/// </summary>
/// <remarks>
///   <para>
///     The macOS backend builds its render timer from <c>CVDisplayLinkCreateWithActiveCGDisplays</c>
///     while <c>AppBuilder</c> is setting the application up. While no display is active that call
///     fails with native code -6661, and the failure cannot be undone in the same process:
///     <c>AppBuilder</c> keeps process-wide static state that refuses a second setup, so the only
///     way back to a working UI is to restart the process.
///   </para>
///   <para>
///     Asking here instead of starting and letting it fail turns each lost startup into a poll that
///     costs microseconds rather than a framework initialization, a stack trace and a restart. The
///     probe is expected to run the same platform call the framework makes, so readiness is decided
///     by that call rather than by an approximation of display state. A probe can still go stale
///     between this answer and the framework asking for itself, which is why the caller must still
///     treat the failure as fatal and exit.
///   </para>
/// </remarks>
public sealed class RenderTimerReadinessGate(
  IRenderTimerReadinessProbe probe,
  TimeProvider timeProvider,
  TimeSpan? initialDelay = null,
  TimeSpan? maxDelay = null,
  TimeSpan? maxWait = null)
{
  private static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromMilliseconds(250);
  private static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromSeconds(2);
  private static readonly TimeSpan DefaultMaxWait = TimeSpan.FromMinutes(30);

  private readonly TimeSpan _initialDelay = initialDelay ?? DefaultInitialDelay;
  private readonly TimeSpan _maxDelay = maxDelay ?? DefaultMaxDelay;
  private readonly TimeSpan _maxWait = maxWait ?? DefaultMaxWait;

  /// <param name="onWaiting">
  ///   Invoked before each wait with the delay about to be used and the attempt number that just
  ///   failed. Callers that log should report the first one and stay quiet after it.
  /// </param>
  public async Task<RenderTimerReadinessOutcome> WaitUntilReadyAsync(
    Action<TimeSpan, int>? onWaiting = null,
    CancellationToken cancellationToken = default)
  {
    var startedAt = timeProvider.GetTimestamp();
    var delay = _initialDelay;
    var attempts = 0;

    while (true)
    {
      cancellationToken.ThrowIfCancellationRequested();

      attempts++;
      var elapsed = timeProvider.GetElapsedTime(startedAt);

      if (probe.IsReady())
      {
        return new RenderTimerReadinessOutcome(true, attempts, elapsed);
      }

      if (elapsed >= _maxWait)
      {
        return new RenderTimerReadinessOutcome(false, attempts, elapsed);
      }

      onWaiting?.Invoke(delay, attempts);

      await Task.Delay(delay, timeProvider, cancellationToken);

      delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _maxDelay.Ticks));
    }
  }
}
