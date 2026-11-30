namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// One device's captured output, fetched on its own so a page of results does not carry every
/// device's stdout and stderr with it.
/// </summary>
public record ScriptRunResultOutputDto(
  string? Stdout,
  bool StdoutTruncated,
  string? Stderr,
  bool StderrTruncated);
