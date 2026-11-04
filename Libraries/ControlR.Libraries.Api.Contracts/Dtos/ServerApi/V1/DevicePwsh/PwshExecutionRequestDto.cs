namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

/// <summary>
/// The target device comes from the route, so the body carries no device id.
/// </summary>
public sealed record PwshExecutionRequestDto(
  string Command,
  int TimeoutSeconds);
