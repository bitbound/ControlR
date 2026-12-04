namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Asks the server to have a device dial back into a relay session. The relay origin is composed by the
/// server, so the caller names only the pair it wants joined.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record StartVncSessionRequestDto(
  Guid SessionId,
  string RelayAccessToken,
  Guid DeviceId,
  int Port);
