namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

/// <summary>
/// One PowerShell command to run to completion on the device, with how long to wait for it.
/// </summary>
public sealed record PwshExecutionRequestDto(
  string Command,
  int TimeoutSeconds);
