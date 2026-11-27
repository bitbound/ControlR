using System.Text.Json;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Agent.Common.Services.Scripts;

public interface IScriptResultSpool
{
  Task<IReadOnlyList<ScriptResultRequestDto>> LoadPending(CancellationToken cancellationToken);
  void Remove(Guid runId);
  Task Save(ScriptResultRequestDto result);
}

/// <summary>
/// Persists finished script results to disk so a restart or a long outage does not lose them. A result is
/// saved before its first upload attempt and removed once the server acknowledges it. The retry worker
/// drains whatever is left. Files hold script output, so they are restricted to the elevated agent the
/// same way app settings are.
/// </summary>
internal class ScriptResultSpool(
  IFileSystem fileSystem,
  IFileSystemPathProvider pathProvider,
  IOptionsAccessor optionsAccessor,
  ILogger<ScriptResultSpool> logger) : IScriptResultSpool
{
  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly ILogger<ScriptResultSpool> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly IFileSystemPathProvider _pathProvider = pathProvider;

  public async Task<IReadOnlyList<ScriptResultRequestDto>> LoadPending(CancellationToken cancellationToken)
  {
    var results = new List<ScriptResultRequestDto>();
    var directory = _pathProvider.GetScriptResultSpoolDirectory();
    if (!_fileSystem.DirectoryExists(directory))
    {
      return results;
    }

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
      catch (JsonException ex)
      {
        // A file that will not parse never will. Move it aside so the retry worker stops re-reading and
        // re-logging it on every pass.
        _logger.LogWarning(ex, "Quarantining unreadable spooled script result {File}.", file);
        TryQuarantine(file);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(ex, "Failed to read spooled script result {File}.", file);
      }
    }

    return results;
  }

  public void Remove(Guid runId)
  {
    var path = PathFor(runId);
    if (_fileSystem.FileExists(path))
    {
      _fileSystem.DeleteFile(path);
    }
  }

  public async Task Save(ScriptResultRequestDto result)
  {
    var directory = _pathProvider.GetScriptResultSpoolDirectory();
    if (!_fileSystem.DirectoryExists(directory))
    {
      _fileSystem.CreateDirectory(directory);
    }

    var path = PathFor(result.RunId);

    // Written under a name the retry pass never reads, then moved onto the real one. A drain that runs
    // while this is writing either sees nothing or sees the finished file, so a partial write cannot be
    // mistaken for a corrupt result and quarantined. The lock is applied before the move, because the
    // retry pass reads by the final name.
    var stagingPath = path + ".tmp";
    await _fileSystem.WriteAllTextAsync(stagingPath, JsonSerializer.Serialize(result));
    _optionsAccessor.RestrictAccess(stagingPath);
    _fileSystem.MoveFile(stagingPath, path, overwrite: true);
  }

  private string PathFor(Guid runId)
  {
    return _fileSystem.JoinPaths(
      Path.DirectorySeparatorChar,
      _pathProvider.GetScriptResultSpoolDirectory(),
      $"{runId}.json");
  }

  private void TryQuarantine(string file)
  {
    try
    {
      _fileSystem.MoveFile(file, file + ".corrupt", overwrite: true);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Could not quarantine spooled script result {File}.", file);
    }
  }
}
