using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Services.AgentHeartbeat;

/// <summary>
///   One device's newest pending beat, plus the server-side facts a beat no longer carries itself.
/// </summary>
/// <param name="Dto">The telemetry the agent reported.</param>
/// <param name="TenantId">Resolved by the handshake, never by the beat.</param>
/// <param name="ConnectionId">
///   The connection the beat arrived on. A drain compares it against the connection registry so a beat
///   queued before a disconnect cannot broadcast the device as online afterwards.
/// </param>
/// <param name="LastSeen">
///   Captured when the beat arrived, not when it is written, or queue depth corrupts it.
/// </param>
public readonly record struct AgentHeartbeatBatchItem(
  AgentHeartbeatRequestDto Dto,
  Guid TenantId,
  string ConnectionId,
  DateTimeOffset LastSeen);
