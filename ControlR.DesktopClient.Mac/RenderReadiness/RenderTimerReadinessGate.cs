namespace ControlR.DesktopClient.Mac.RenderReadiness;

/// <summary>
///   Polls a probe with exponential backoff until it reports ready or the wait limit is reached.
/// </summary>
/// <remarks>
///   The probe should make the same platform call the framework makes, so readiness is that call's
///   verdict rather than an approximation of display state. It can still go stale between its
///   answer and the framework asking for itself, so the caller must treat a later render timer
///   failure as fatal and exit.
/// </remarks>
public sealed class RenderTimerReadinessGate(
  TimeProvider timeProvider,
  TimeSpan? initialDelay = null,
  TimeSpan? maxDelay = null,
  TimeSpan? maxWait = null)
{
  private static readonly TimeSpan _defaultInitialDelay = TimeSpan.FromMilliseconds(250);
  private static readonly TimeSpan _defaultMaxDelay = TimeSpan.FromSeconds(2);
  private static readonly TimeSpan _defaultMaxWait = TimeSpan.FromMinutes(30);

  private readonly TimeSpan _initialDelay = Positive(initialDelay ?? _defaultInitialDelay, nameof(initialDelay));
  private readonly TimeSpan _maxDelay = Positive(maxDelay ?? _defaultMaxDelay, nameof(maxDelay));
  private readonly TimeSpan _maxWait = Positive(maxWait ?? _defaultMaxWait, nameof(maxWait));

  /// <summary>
  ///   <paramref name="onWaiting"/> is invoked before each wait with the delay about to be used and
  ///   the attempt number that just failed.
  /// </summary>
  public async Task<RenderTimerReadinessOutcome> WaitUntilReady(
    Func<bool> probe,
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

      if (probe())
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

  private static TimeSpan Positive(TimeSpan value, string paramName) =>
    value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(paramName, value, "The duration must be positive.");
}
