using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// The script runs still waiting on the calling device, handed over on pull so a reconnect repairs missed
/// dispatches. Each item is the same payload the server pushes, so the agent queues it unchanged.
/// </summary>
public record ScriptDispatchesResponseDto(
  IReadOnlyList<ScriptDispatchRequestDto> Items);
