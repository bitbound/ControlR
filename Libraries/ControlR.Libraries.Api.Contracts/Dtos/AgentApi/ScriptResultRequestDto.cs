namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// A finished background script result the agent uploads to the server. The device id is the calling
/// device's own id, which the signature already proves, and the run and execution ids tie the result to
/// the dispatch the server made. Output is truncated agent-side before it reaches this payload.
/// </summary>
public record ScriptResultRequestDto(
  Guid DeviceId,
  Guid RunId,
  Guid ExecutionId,
  int ExitCode,
  string Stdout,
  bool StdoutTruncated,
  string Stderr,
  bool StderrTruncated,
  bool TimedOut);