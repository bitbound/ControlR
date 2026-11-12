
namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// What one device produced for one run. A device that was offline, or that the schedule's identity no
/// longer reaches, still appears here with its status, so a missing device is reported instead of
/// leaving a gap the reader has to notice.
/// </summary>
public record ScriptRunResultDto(
  Guid Id,
  Guid RunId,
  Guid? DeviceId,
  string DeviceName,
  ScriptRunResultStatus Status,
  DateTimeOffset StartedAt,
  DateTimeOffset? FinishedAt,
  int? ExitCode,
  string? Stdout,
  bool StdoutTruncated,
  string? Stderr,
  bool StderrTruncated,
  bool TimedOut,
  string? Reason);
