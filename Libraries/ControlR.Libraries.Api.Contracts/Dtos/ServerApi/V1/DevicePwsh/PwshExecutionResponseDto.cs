namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

/// <summary>
/// The result of running one PowerShell command to completion on the device. A command that ran but
/// reported errors is still a successful request, so its failure text lands in <c>Stderr</c> with a
/// non-zero <c>ExitCode</c> rather than in an error response. <c>ExitCode</c> is the code the command
/// asked the shell to exit with, or the exit code of the last native command it ran, or <c>-1</c> when
/// it was stopped for outliving the caller's timeout.
/// </summary>
public sealed record PwshExecutionResponseDto(
  int ExitCode,
  string Stdout,
  string Stderr,
  bool TimedOut);
