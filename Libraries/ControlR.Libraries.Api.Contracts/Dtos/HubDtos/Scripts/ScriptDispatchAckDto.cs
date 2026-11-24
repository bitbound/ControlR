namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// The agent's receipt confirmation for a background dispatch, sent before the script runs. It moves
/// the device's run record from Dispatched to Running so the server can tell a lost push from a long
/// run. It carries no result.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record ScriptDispatchAckDto(
  Guid DeviceId,
  Guid RunId,
  Guid ExecutionId);