namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

/// <summary>
/// The result of running one PowerShell command to completion on the device. A command that ran but
/// reported errors is still a successful request, so its failure text lands in <c>Stderr</c> with a
/// non-zero <c>ExitCode</c> rather than in an error response.
/// </summary>
public sealed record PwshExecutionResponseDto(
  int ExitCode,
  string Stdout,
  string Stderr,
  bool TimedOut);
