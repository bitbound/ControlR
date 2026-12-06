namespace ControlR.Agent.Common.Services.Scripts;

/// <summary>
/// Pulls the script runs still waiting on this device and queues them, called after a hub
/// connect or reconnect and after a worker finishes a job. The queue declines anything already
/// started, in flight, or refused. A failed pull retries a bounded number of times on a short
/// backoff while the device is idle; queued work and shutdown skip the retries, since the next
/// completion or connect pulls again.
/// </summary>
public interface IScriptDispatchPuller
{
  Task Pull(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IScriptDispatchPuller"/>
internal class ScriptDispatchPuller(
  IControlrApi api,
  IScriptDispatchQueue queue,
  ILogger<ScriptDispatchPuller> logger,
  TimeProvider timeProvider) : IScriptDispatchPuller
{
  private static readonly TimeSpan[] _retryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

  private readonly IControlrApi _api = api;
  private readonly ILogger<ScriptDispatchPuller> _logger = logger;
  private readonly IScriptDispatchQueue _queue = queue;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task Pull(CancellationToken cancellationToken)
  {
    for (var attempt = 0; ; attempt++)
    {
      try
      {
        var result = await _api.Agent.ScriptDispatches.GetPendingDispatches(cancellationToken);
        if (result.IsSuccess)
        {
          foreach (var dispatch in result.Value.Items)
          {
            _queue.TryAdd(dispatch);
          }

          return;
        }

        _logger.LogWarning("Script dispatch pull was refused: {Reason}", result.Reason);
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Script dispatch pull failed.");
      }

      // ControlrApi reports cancellation as a failed result, so shutdown lands here, not in a catch.
      // Queued work needs no retry either: the next job completion pulls again.
      if (cancellationToken.IsCancellationRequested || _queue.HasPending)
      {
        return;
      }

      if (attempt == _retryDelays.Length)
      {
        _logger.LogWarning("Script dispatch pull gave up. The next job completion or reconnect pulls again.");
        return;
      }

      try
      {
        await Task.Delay(_retryDelays[attempt], _timeProvider, cancellationToken);
      }
      catch (OperationCanceledException)
      {
        return;
      }
    }
  }
}
