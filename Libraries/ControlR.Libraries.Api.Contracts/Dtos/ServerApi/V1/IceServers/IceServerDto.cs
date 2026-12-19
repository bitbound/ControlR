namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.IceServers;

public record IceServerDto(
  IReadOnlyList<string> Urls,
  string? Username,
  string? Credential);
