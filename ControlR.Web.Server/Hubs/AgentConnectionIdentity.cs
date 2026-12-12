
namespace ControlR.Web.Server.Hubs;

/// <summary>
///   What a successful handshake leaves on the connection. A heartbeat is trusted only because this is
///   present, which is what lets the beat itself carry no signature.
/// </summary>
/// <param name="DeviceId">The device whose key verified the handshake.</param>
/// <param name="TenantId">Server-resolved tenant. Never taken from a beat.</param>
internal readonly record struct AgentConnectionIdentity(Guid DeviceId, Guid TenantId);
