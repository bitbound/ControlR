using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Hubs;

/// <summary>
///   A handshake that verified, before anything has been persisted.
/// </summary>
/// <param name="Identity">What to store on the connection.</param>
/// <param name="DeviceDto">The report with its tenant resolved by the server.</param>
/// <param name="ExistingDevice">
///   The row as loaded during verification, or null for a device the server has never seen.
/// </param>
/// <param name="NewDevicePublicKey">
///   The caller-supplied key, set for a never-seen device or a self-bootstrap re-adoption. Null
///   leaves a known device's stored key unchanged.
/// </param>
internal readonly record struct AuthenticatedAgentUpdate(
  AgentConnectionIdentity Identity,
  DeviceUpdateRequestDto DeviceDto,
  Device? ExistingDevice,
  string? NewDevicePublicKey);
