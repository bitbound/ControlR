using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Agent.Common.Services.Scripts;

/// <summary>
/// Durable record of the runs this device has started. A marker is written before execution and kept
/// until it ages out, so a redelivery cannot run the same job twice, even across a restart or after the
/// result was already accepted.
/// </summary>
public interface IScriptRunLedger
{
  bool HasStarted(Guid runId);

  Task MarkStarted(Guid runId);
}

/// <inheritdoc cref="IScriptRunLedger"/>
internal class ScriptRunLedger : IScriptRunLedger
{
  private static readonly TimeSpan _maxMarkerAge = TimeSpan.FromDays(7);
  private static readonly TimeSpan _sweepInterval = TimeSpan.FromHours(1);

  private readonly IFileSystem _fileSystem;
  private readonly Lock _gate = new();
  private readonly ILogger<ScriptRunLedger> _logger;
  private readonly IFileSystemPathProvider _pathProvider;
  private readonly HashSet<Guid> _started = [];
  private readonly TimeProvider _timeProvider;

  private DateTimeOffset _lastSweep;
  private bool _loaded;

  public ScriptRunLedger(
    IFileSystem fileSystem,
    IFileSystemPathProvider pathProvider,
    TimeProvider timeProvider,
    ILogger<ScriptRunLedger> logger)
  {
    _fileSystem = fileSystem;
    _pathProvider = pathProvider;
    _timeProvider = timeProvider;
    _logger = logger;

    // Loaded before the first dispatch can arrive, because the queue's dedup check is synchronous.
    _loaded = TryLoad(out var loaded);
    foreach (var runId in loaded)
    {
      _started.Add(runId);
    }

    _lastSweep = _timeProvider.GetUtcNow();
  }

  public bool HasStarted(Guid runId)
  {
    lock (_gate)
    {
      return _started.Contains(runId);
    }
  }

  public async Task MarkStarted(Guid runId)
  {
    // A load that failed must not fail open. Retry it outside the gate so the hub dispatch loop's
    // HasStarted is not blocked on file I/O, then merge what it recovered.
    if (!_loaded)
    {
      var success = TryLoad(out var loaded);
      lock (_gate)
      {
        if (success)
        {
          foreach (var id in loaded)
          {
            _started.Add(id);
          }

          _loaded = true;
        }
      }
    }

    lock (_gate)
    {
      // Refuse when the ledger still cannot be read, or when the retry load recovered this run's marker
      // from a prior lifetime. Either way, executing risks running the job twice.
      if (!_loaded || _started.Contains(runId))
      {
        throw new IOException("The script run cannot be recorded safely; the ledger is unreadable or the run already started.");
      }
    }

    var directory = _pathProvider.GetScriptRunLedgerDirectory();
    if (!_fileSystem.DirectoryExists(directory))
    {
      _fileSystem.CreateDirectory(directory);
    }

    var path = PathFor(runId);

    // Written under a staging name and moved on, so a crash mid-write leaves no half-named marker.
    var stagingPath = path + ".tmp";
    await _fileSystem.WriteAllTextAsync(stagingPath, string.Empty, flushToDisk: true);
    _fileSystem.MoveFile(stagingPath, path, overwrite: true);

    lock (_gate)
    {
      _started.Add(runId);
    }

    SweepIfDue();
  }

  private string PathFor(Guid runId)
  {
    return _fileSystem.JoinPaths(
      Path.DirectorySeparatorChar,
      _pathProvider.GetScriptRunLedgerDirectory(),
      runId.ToString());
  }

  // Markers are write-once, so they are swept when a run starts, at most hourly, rather than cleared per
  // run. Without this a long-uptime agent keeps one file per executed run until its next restart.
  private void SweepIfDue()
  {
    lock (_gate)
    {
      var now = _timeProvider.GetUtcNow();
      if (now - _lastSweep < _sweepInterval)
      {
        return;
      }

      _lastSweep = now;
    }

    try
    {
      var directory = _pathProvider.GetScriptRunLedgerDirectory();
      if (!_fileSystem.DirectoryExists(directory))
      {
        return;
      }

      foreach (var file in _fileSystem.GetFiles(directory, "*"))
      {
        try
        {
          var age = _timeProvider.GetLocalNow().DateTime - _fileSystem.GetFileInfo(file).LastWriteTime;
          if (age <= _maxMarkerAge)
          {
            continue;
          }

          _fileSystem.DeleteFile(file);
          if (Guid.TryParse(Path.GetFileName(file), out var runId))
          {
            lock (_gate)
            {
              _started.Remove(runId);
            }
          }
        }
        catch (Exception ex)
        {
          _logger.LogWarning(ex, "Failed to sweep script run marker {File}.", file);
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to sweep the script run ledger.");
    }
  }

  private bool TryLoad(out HashSet<Guid> loaded)
  {
    loaded = [];

    try
    {
      var directory = _pathProvider.GetScriptRunLedgerDirectory();
      if (!_fileSystem.DirectoryExists(directory))
      {
        return true;
      }

      foreach (var file in _fileSystem.GetFiles(directory, "*"))
      {
        try
        {
          var age = _timeProvider.GetLocalNow().DateTime - _fileSystem.GetFileInfo(file).LastWriteTime;
          if (age > _maxMarkerAge)
          {
            _fileSystem.DeleteFile(file);
            continue;
          }
        }
        catch (Exception ex)
        {
          // Cannot age-check it; remember it rather than risk running the job twice.
          _logger.LogWarning(ex, "Failed to age-check script run marker {File}.", file);
        }

        if (Guid.TryParse(Path.GetFileName(file), out var runId))
        {
          loaded.Add(runId);
        }
      }

      return true;
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to load the script run ledger; started runs are not remembered.");
      return false;
    }
  }
}
