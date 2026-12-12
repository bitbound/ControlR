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
/// Persists finished script results to disk so a restart or an outage delays them instead of losing them.
/// The files hold script output, so they are restricted to the elevated agent like app settings are.
/// </summary>
internal class ScriptResultSpool(
  IFileSystem fileSystem,
  IFileSystemPathProvider pathProvider,
  IOptionsAccessor optionsAccessor,
  ILogger<ScriptResultSpool> logger,
  TimeProvider timeProvider) : IScriptResultSpool
{
  private static readonly TimeSpan _maxFileAge = TimeSpan.FromDays(7);

  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly ILogger<ScriptResultSpool> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly IFileSystemPathProvider _pathProvider = pathProvider;
  private readonly TimeProvider _timeProvider = timeProvider;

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

    // The sweep runs after the results are collected so an aged result still gets one upload attempt.
    foreach (var file in _fileSystem.GetFiles(directory, "*"))
    {
      try
      {
        var age = _timeProvider.GetLocalNow().DateTime - _fileSystem.GetFileInfo(file).LastWriteTime;
        if (age > _maxFileAge)
        {
          _fileSystem.DeleteFile(file);
          _logger.LogWarning(
            "Deleted spooled script result file {File} after {Age} on disk.",
            file,
            age);
        }
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(ex, "Failed to delete aged spooled script result file {File}.", file);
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
    try
    {
      await _fileSystem.WriteAllTextAsync(stagingPath, JsonSerializer.Serialize(result), flushToDisk: true);
      _optionsAccessor.RestrictAccess(stagingPath);
      _fileSystem.MoveFile(stagingPath, path, overwrite: true);
    }
    catch
    {
      // A throw after the staging write would strand the .tmp, so remove it before the rethrow.
      TryDeleteStagingFile(stagingPath);
      throw;
    }
  }

  private string PathFor(Guid runId)
  {
    return _fileSystem.JoinPaths(
      Path.DirectorySeparatorChar,
      _pathProvider.GetScriptResultSpoolDirectory(),
      $"{runId}.json");
  }

  private void TryDeleteStagingFile(string stagingPath)
  {
    try
    {
      if (_fileSystem.FileExists(stagingPath))
      {
        _fileSystem.DeleteFile(stagingPath);
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Could not clean up the spooled script result staging file {File}.", stagingPath);
    }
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
