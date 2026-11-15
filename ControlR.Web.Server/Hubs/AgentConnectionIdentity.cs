using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Hubs;

/// <summary>
///   What a successful handshake leaves on the connection. A heartbeat is trusted only because this is
///   present, which is what lets the beat itself carry no signature.
/// </summary>
/// <param name="DeviceId">The device whose key verified the handshake.</param>
/// <param name="TenantId">Server-resolved tenant. Never taken from a beat.</param>
internal readonly record struct AgentConnectionIdentity(Guid DeviceId, Guid TenantId);

/// <summary>
///   A handshake that verified, before anything has been persisted.
/// </summary>
/// <param name="Identity">What to store on the connection.</param>
/// <param name="DeviceDto">The report with its tenant resolved by the server.</param>
/// <param name="ExistingDevice">
///   The row as loaded during verification, or null for a device the server has never seen.
/// </param>
/// <param name="NewDevicePublicKey">
///   The caller-supplied key, set only for a never-seen device. A known device's stored key is never
///   replaced, so a null here is what keeps that guarantee.
/// </param>
internal readonly record struct AuthenticatedAgentUpdate(
  AgentConnectionIdentity Identity,
  DeviceUpdateRequestDto DeviceDto,
  Device? ExistingDevice,
  string? NewDevicePublicKey);
