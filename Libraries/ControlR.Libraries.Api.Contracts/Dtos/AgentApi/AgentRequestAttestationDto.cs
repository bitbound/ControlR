namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// The body an agent signs to prove a REST request came from it. It names the request it authorizes,
/// so a signature captured from one call cannot be replayed against a different verb or path. It
/// authenticates the caller and says nothing about the request body.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record AgentRequestAttestationDto(
  Guid DeviceId,
  string Method,
  string PathAndQuery);
