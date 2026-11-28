using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// A finished background script result the agent uploads. The signature already proves the device id, and
/// the output is truncated agent-side before it reaches this payload.
/// </summary>
/// <remarks>
/// Status is required because an omitted field would bind to its default, Succeeded, and record a failure
/// as a success.
/// </remarks>
public record ScriptResultRequestDto(
  Guid DeviceId,
  Guid RunId,
  [property: JsonRequired]
  ScriptRunResultStatus Status,
  int? ExitCode,
  string Stdout,
  bool StdoutTruncated,
  string Stderr,
  bool StderrTruncated);