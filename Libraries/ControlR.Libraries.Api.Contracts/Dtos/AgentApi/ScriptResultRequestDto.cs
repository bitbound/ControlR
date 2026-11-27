using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// A finished background script result the agent uploads to the server. The device id is the calling
/// device's own id, which the signature already proves, and the run id ties the result to the dispatch
/// the server made. Output is truncated agent-side before it reaches this payload.
/// </summary>
/// <remarks>
/// The agent reports the outcome rather than a flag, because a job that expired in the queue never ran
/// and so has no exit code or timeout to describe it.
/// <para>
/// <see cref="Status"/> is marked required because its default is a legal value. A body that leaves it
/// out would otherwise bind to <see cref="ScriptRunResultStatus.Succeeded"/>, which is zero, and the
/// endpoint would record a failure as a success.
/// </para>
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