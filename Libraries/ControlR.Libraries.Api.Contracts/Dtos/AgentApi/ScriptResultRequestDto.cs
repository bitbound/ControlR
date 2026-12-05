using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ControlR.Libraries.Api.Contracts.Constants;

namespace ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

/// <summary>
/// A finished background script result the agent uploads. The signature already proves the device id. The
/// agent caps each output stream at the same width as the column that stores it, so the truncated flags
/// say when output was dropped.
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
  [property: MaxLength(DtoLimits.ScriptResultOutputMaxLength)]
  string Stdout,
  bool StdoutTruncated,
  [property: MaxLength(DtoLimits.ScriptResultOutputMaxLength)]
  string Stderr,
  bool StderrTruncated,
  [property: MaxLength(DtoLimits.ScriptContentMaxLength)]
  string? Command = null,
  int? TimeoutSeconds = null);
