namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;

[MessagePackObject(keyAsPropertyName: true)]
public record PwshExecuteResponseDto(
  int ExitCode,
  string Stdout,
  bool StdoutTruncated,
  string Stderr,
  bool StderrTruncated,
  bool TimedOut);
