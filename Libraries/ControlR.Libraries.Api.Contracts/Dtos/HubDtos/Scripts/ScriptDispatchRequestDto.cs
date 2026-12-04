namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// A background script dispatched to an agent, pushed or pulled, without waiting for the result. The run
/// id keys the agent's local job and its later upload, and the schedule id bounds overlap on the device.
/// </summary>
/// <remarks>
/// <see cref="Timeout"/> is the author's limit on the run. <see cref="Cutoff"/> is how much longer the
/// dispatch is worth starting at all, counted from when the agent receives it, so the two machines never
/// have to agree on the time.
/// </remarks>
[MessagePackObject(keyAsPropertyName: true)]
public record ScriptDispatchRequestDto(
  Guid RunId,
  Guid ScheduleId,
  string Command,
  TimeSpan Timeout,
  TimeSpan Cutoff);
