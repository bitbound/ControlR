namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// A finished background script result the agent uploads to the server. The device id is the calling
/// device's own id, which the signature already proves, and the run id ties the result to the dispatch
/// the server made. Output is truncated agent-side before it reaches this payload.
/// </summary>
public record ScriptResultRequestDto(
  Guid DeviceId,
  Guid RunId,
  int ExitCode,
  string Stdout,
  bool StdoutTruncated,
  string Stderr,
  bool StderrTruncated,
  bool TimedOut);