namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// A background script the server pushes to many agents at once without waiting for the result. The
/// payload is uniform across the batch. The run id keys the agent's local job and its later result
/// upload, and the agent already knows its own device id.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record ScriptDispatchRequestDto(
  Guid RunId,
  string Command,
  int TimeoutSeconds);