namespace ControlR.Agent.Common.Services.Scripts;

/// <summary>
/// Pulls the script runs still waiting on this device and queues them, called after a hub
/// connect or reconnect and after a worker finishes a job. The queue declines anything already
/// started, in flight, or refused.
/// </summary>
public interface IScriptDispatchPuller
{
  Task Pull(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IScriptDispatchPuller"/>
internal class ScriptDispatchPuller(
  IControlrApi api,
  IScriptDispatchQueue queue,
  ILogger<ScriptDispatchPuller> logger) : IScriptDispatchPuller
{
  private readonly IControlrApi _api = api;
  private readonly ILogger<ScriptDispatchPuller> _logger = logger;
  private readonly IScriptDispatchQueue _queue = queue;

  public async Task Pull(CancellationToken cancellationToken)
  {
    try
    {
      var result = await _api.Agent.ScriptDispatches.GetPendingDispatches(cancellationToken);
      if (!result.IsSuccess)
      {
        _logger.LogWarning("Script dispatch pull was refused: {Reason}", result.Reason);
        return;
      }

      foreach (var dispatch in result.Value.Items)
      {
        // A declined item is already running, remembered from a prior run, refused earlier, or its schedule is busy.
        _queue.TryAdd(dispatch);
      }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      // Shutdown; the next connect pulls again.
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Script dispatch pull failed; the next completion or reconnect will retry.");
    }
  }
}
