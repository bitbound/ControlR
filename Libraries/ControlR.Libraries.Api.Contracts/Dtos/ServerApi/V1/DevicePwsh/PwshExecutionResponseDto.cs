namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

/// <summary>
/// The result of running one PowerShell command to completion on the device. A command that ran but
/// reported errors is still a successful request, so its failure text lands in <c>Stderr</c> with a
/// non-zero <c>ExitCode</c>. <c>ExitCode</c> is the code the command asked the shell to exit with, the
/// exit code of the last native command it ran, or <c>-1</c> when it was stopped for outliving the
/// caller's timeout. A truncated stream has its flag set and keeps its beginning and its end.
/// <c>Stdout</c> also carries host output such as <c>Write-Host</c> and <c>Write-Information</c>.
/// </summary>
public sealed record PwshExecutionResponseDto(
  int ExitCode,
  string Stdout,
  bool StdoutTruncated,
  string Stderr,
  bool StderrTruncated,
  bool TimedOut);
