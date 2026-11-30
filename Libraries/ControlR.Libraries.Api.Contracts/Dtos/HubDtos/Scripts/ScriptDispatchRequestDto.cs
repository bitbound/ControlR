namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// A background script the server pushes to many agents at once without waiting for the result. One
/// payload serves the batch, and the run id keys both the agent's local job and its later upload.
/// </summary>
/// <remarks>
/// <see cref="Timeout"/> is the author's limit on the run. <see cref="Cutoff"/> is how much longer the
/// dispatch is worth starting at all, counted from when the agent receives it, so the two machines never
/// have to agree on the time.
/// </remarks>
[MessagePackObject(keyAsPropertyName: true)]
public record ScriptDispatchRequestDto(
  Guid RunId,
  string Command,
  TimeSpan Timeout,
  TimeSpan Cutoff);
