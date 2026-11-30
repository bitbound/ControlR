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
  void Complete(Guid runId);

  IAsyncEnumerable<ScriptJob> ReadAll(CancellationToken cancellationToken);

  bool TryAdd(ScriptDispatchRequestDto request);
}

/// <summary>
/// Holds the background scripts the server pushed until a worker runs them. A run id is remembered
/// while its job is queued or running, so a redelivered dispatch does not run the same script twice.
/// </summary>
internal class ScriptDispatchQueue(TimeProvider timeProvider) : IScriptDispatchQueue
{
  private readonly Channel<ScriptJob> _channel = Channel.CreateUnbounded<ScriptJob>();
  private readonly Lock _gate = new();
  private readonly HashSet<Guid> _inFlight = [];
  private readonly TimeProvider _timeProvider = timeProvider;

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

  public bool TryAdd(ScriptDispatchRequestDto request)
  {
    lock (_gate)
    {
      if (!_inFlight.Add(request.RunId))
      {
        return false;
      }
    }

    var cutoffAt = _timeProvider.GetUtcNow().Add(request.Cutoff);
    _channel.Writer.TryWrite(new ScriptJob(request, cutoffAt));
    return true;
  }
}
