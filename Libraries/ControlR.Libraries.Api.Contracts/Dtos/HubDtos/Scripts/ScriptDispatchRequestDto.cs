namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// A background script the server pushes to many agents at once without waiting for the result. The
/// payload is uniform across the batch. The run id keys the agent's local job and its later result
/// upload, and the agent already knows its own device id.
/// </summary>
/// <remarks>
/// <see cref="Timeout"/> is the author's limit on how long the script may run. <see cref="Cutoff"/> is
/// how much longer the dispatch is worth running at all, counted from the moment the agent receives it.
/// The agent adds it to its own clock, so the two machines never have to agree on the time. A job that
/// reaches the front of the queue after its cutoff reports Expired without running.
/// </remarks>
[MessagePackObject(keyAsPropertyName: true)]
public record ScriptDispatchRequestDto(
  Guid RunId,
  string Command,
  TimeSpan Timeout,
  TimeSpan Cutoff);