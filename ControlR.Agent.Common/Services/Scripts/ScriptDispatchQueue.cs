using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Agent.Common.Services.Scripts;

/// <summary>
/// A dispatch the agent has accepted, with the instant it stops being worth running. The instant is
/// stamped from the agent's own clock, so the server's clock never enters the comparison.
/// </summary>
public record ScriptJob(ScriptDispatchRequestDto Request, DateTimeOffset CutoffAt);

public interface IScriptDispatchQueue
{
  /// <summary>
  /// True when a job is queued but not yet read by a worker.
  /// </summary>
  bool HasPending { get; }

  void Complete(Guid runId);

  IAsyncEnumerable<ScriptJob> ReadAll(CancellationToken cancellationToken);

  /// <summary>
  /// Marks a run id the handler declined as inadmissible for this process, so later pulls cannot re-admit it.
  /// </summary>
  void Refuse(Guid runId);

  bool TryAdd(ScriptDispatchRequestDto request);
}

/// <summary>
/// Holds the background scripts dispatched to this device until a worker runs them. A run id already
/// queued, running, remembered in the durable ledger, or refused by the handler is not admitted twice.
/// One run per schedule is in flight at a time, because only the device knows what it is still running.
/// </summary>
internal class ScriptDispatchQueue(TimeProvider timeProvider, IScriptRunLedger ledger) : IScriptDispatchQueue
{
  private readonly Channel<ScriptJob> _channel = Channel.CreateUnbounded<ScriptJob>();
  private readonly Lock _gate = new();
  private readonly Dictionary<Guid, Guid> _inFlight = [];
  private readonly IScriptRunLedger _ledger = ledger;
  private readonly HashSet<Guid> _refused = [];
  private readonly TimeProvider _timeProvider = timeProvider;

  public bool HasPending => _channel.Reader.Count > 0;

  public void Complete(Guid runId)
  {
    lock (_gate)
    {
      _inFlight.Remove(runId);
    }
  }

  public IAsyncEnumerable<ScriptJob> ReadAll(CancellationToken cancellationToken)
  {
    return _channel.Reader.ReadAllAsync(cancellationToken);
  }

  public void Refuse(Guid runId)
  {
    lock (_gate)
    {
      _ = _refused.Add(runId);
    }
  }

  public bool TryAdd(ScriptDispatchRequestDto request)
  {
    lock (_gate)
    {
      if (_inFlight.ContainsKey(request.RunId) || _refused.Contains(request.RunId) || _ledger.HasStarted(request.RunId))
      {
        return false;
      }

      // A skipped overlap window stays eligible for a later pull until its deadline passes.
      if (_inFlight.Values.Contains(request.ScheduleId))
      {
        return false;
      }

      _inFlight[request.RunId] = request.ScheduleId;
    }

    var cutoffAt = _timeProvider.GetUtcNow().Add(request.Cutoff);
    _channel.Writer.TryWrite(new ScriptJob(request, cutoffAt));
    return true;
  }
}
