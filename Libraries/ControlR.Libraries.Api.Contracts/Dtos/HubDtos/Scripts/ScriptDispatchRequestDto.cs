namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// A background script the server pushes to many agents at once without waiting for the result. The
/// payload is uniform across the batch, so the execution id is not carried here. Each side derives it
/// from the run id and the device's own id through <see cref="ScriptExecutionIds"/>, which keys the
/// agent's local job and its later result upload.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record ScriptDispatchRequestDto(
  Guid RunId,
  string Command,
  int TimeoutSeconds);