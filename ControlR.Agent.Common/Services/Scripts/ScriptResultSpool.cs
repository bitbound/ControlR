using System.Text.Json;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Agent.Common.Services.Scripts;

public interface IScriptResultSpool
{
  Task<IReadOnlyList<ScriptResultRequestDto>> LoadPending(CancellationToken cancellationToken);
  void Remove(Guid executionId);
  Task Save(ScriptResultRequestDto result, CancellationToken cancellationToken);
}

/// <summary>
/// Persists finished script results to disk so a restart or a long outage does not lose them. A result is
/// saved before its first upload attempt and removed once the server acknowledges it. The retry worker
/// drains whatever is left.
/// </summary>
internal class ScriptResultSpool(
  IFileSystem fileSystem,
  IFileSystemPathProvider pathProvider,
  ILogger<ScriptResultSpool> logger) : IScriptResultSpool
{
  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly ILogger<ScriptResultSpool> _logger = logger;
  private readonly IFileSystemPathProvider _pathProvider = pathProvider;

  public async Task<IReadOnlyList<ScriptResultRequestDto>> LoadPending(CancellationToken cancellationToken)
  {
    var directory = _pathProvider.GetScriptResultSpoolDirectory();
    var results = new List<ScriptResultRequestDto>();

    foreach (var file in _fileSystem.GetFiles(directory, "*.json"))
    {
      try
      {
        var json = await _fileSystem.ReadAllTextAsync(file, cancellationToken);
        if (JsonSerializer.Deserialize<ScriptResultRequestDto>(json) is { } result)
        {
          results.Add(result);
        }
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(ex, "Failed to read spooled script result {File}.", file);
      }
    }

    return results;
  }

  public void Remove(Guid executionId)
  {
    var path = PathFor(executionId);
    if (_fileSystem.FileExists(path))
    {
      _fileSystem.DeleteFile(path);
    }
  }

  public async Task Save(ScriptResultRequestDto result, CancellationToken cancellationToken)
  {
    await _fileSystem.WriteAllTextAsync(PathFor(result.ExecutionId), JsonSerializer.Serialize(result));
  }

  private string PathFor(Guid executionId)
  {
    return _fileSystem.JoinPaths(
      Path.DirectorySeparatorChar,
      _pathProvider.GetScriptResultSpoolDirectory(),
      $"{executionId}.json");
  }
}