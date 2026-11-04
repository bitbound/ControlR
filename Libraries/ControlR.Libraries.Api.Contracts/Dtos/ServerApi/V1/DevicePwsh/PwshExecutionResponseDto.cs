namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;

/// <summary>
/// The result of running one PowerShell command to completion on the device. A command that ran but
/// reported errors is still a successful request, so its failure text lands in <c>Stderr</c> with a
/// non-zero <c>ExitCode</c> rather than in an error response. <c>ExitCode</c> is the code the command
/// asked the shell to exit with, or the exit code of the last native command it ran, or <c>-1</c> when
/// it was stopped for outliving the caller's timeout.
/// </summary>
/// <remarks>
/// Each stream is capped at the most that fits one hub message. When one is cut short its flag is
/// <see langword="true" /> and the retained text keeps the beginning and the end, joined by a marker
/// naming the omission.
/// </remarks>
public sealed record PwshExecutionResponseDto(
  int ExitCode,
  string Stdout,
  bool StdoutTruncated,
  string Stderr,
  bool StderrTruncated,
  bool TimedOut);
