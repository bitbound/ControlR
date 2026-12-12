using System.Collections.Concurrent;
using System.Text;

namespace ControlR.Libraries.Shared.Services.Logging;

public class FileLogger(
  string componentVersion,
  string categoryName,
  Func<string> logPathFactory,
  TimeSpan logRetention) : ILogger
{
  private static readonly SemaphoreSlim _innerLock = new(1, 1);
  private static readonly SemaphoreSlim _outerLock = new(2, 2);
  private static readonly ConcurrentStack<string> _scopeStack = new();
  private static readonly TimeSpan _writeInterval = TimeSpan.FromSeconds(3);
  private static readonly ConcurrentQueue<string> _writeQueue = new();

  private DateTimeOffset _lastLogCleanup;

  /// <summary>
  /// Writes everything queued so far to <paramref name="logPathFactory"/>, without the pause the
  /// periodic drain holds after each write. Queue and locks are static, so this drains for every
  /// logger in the process into the single path the caller supplies.
  /// </summary>
  public static async Task Flush(Func<string> logPathFactory)
  {
    string? logPath = null;
    try
    {
      await _innerLock.WaitAsync();
      try
      {
        var outputBuilder = new StringBuilder();
        while (_writeQueue.TryDequeue(out var message))
        {
          outputBuilder.AppendLine(message);
        }

        if (outputBuilder.Length == 0)
        {
          return;
        }

        logPath = logPathFactory();
        var logDirectory = Path.GetDirectoryName(logPath);
        ArgumentNullException.ThrowIfNull(logDirectory);
        Directory.CreateDirectory(logDirectory);
        await File.AppendAllTextAsync(logPath, outputBuilder.ToString());
      }
      finally
      {
        _innerLock.Release();
      }
    }
    catch (Exception ex)
    {
      // A lost exit-time flush is already invisible to the log it was writing, so the destination and
      // the stack have to reach stderr. Message alone leaves neither.
      Console.Error.WriteLine(
        $"Error while flushing the log queue to {logPath ?? "(path not resolved)"}. {ex}");
    }
  }

  public IDisposable? BeginScope<TState>(TState state)
    where TState : notnull
  {
    _scopeStack.Push($"{state}");
    return new NoopDisposable();
  }

  public bool IsEnabled(LogLevel logLevel)
  {
    return logLevel switch
    {
#if DEBUG
      LogLevel.Trace or LogLevel.Debug => true,
#endif
      LogLevel.Information or LogLevel.Warning or LogLevel.Error or LogLevel.Critical => true,
      _ => false
    };
  }

  public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
    Func<TState, Exception?, string> formatter)
  {
    try
    {
      var message = FormatLogEntry(logLevel, categoryName, $"{state}", exception, [.. _scopeStack]);
      _writeQueue.Enqueue(message);

      DrainWriteQueue().Forget();
    }
    catch (Exception ex)
    {
      // Consumers log through this provider while stdout carries a protocol, so self-failure
      // diagnostics go to stderr.
      Console.Error.WriteLine($"Error queuing log entry: {ex.Message}");
    }
  }

  private void CheckLogFileExists()
  {
    var logPath = logPathFactory();
    var logDirectory = Path.GetDirectoryName(logPath);
    ArgumentNullException.ThrowIfNull(logDirectory);
    Directory.CreateDirectory(logDirectory);
    if (!File.Exists(logPath))
    {
      File.Create(logPath).Close();
    }
  }

  private void CleanupLogs()
  {
    if (DateTimeOffset.Now - _lastLogCleanup < TimeSpan.FromDays(1))
    {
      return;
    }

    _lastLogCleanup = DateTimeOffset.Now;

    var logDirectory = Path.GetDirectoryName(logPathFactory());
    ArgumentNullException.ThrowIfNull(logDirectory);
    var logFiles = Directory.GetFiles(logDirectory)
      .Select(x => new FileInfo(x))
      .Where(x => DateTime.Now - x.CreationTime > logRetention);

    foreach (var file in logFiles)
    {
      try
      {
        file.Delete();
      }
      catch (Exception ex)
      {
        Console.Error.WriteLine($"Error while trying to delete log file {file.FullName}.  Message: {ex.Message}");
      }
    }
  }

  private async Task DrainWriteQueue()
  {
    if (!await _outerLock.WaitAsync(0))
    {
      return;
    }

    try
    {
      await _innerLock.WaitAsync();

      try
      {
        CheckLogFileExists();
        CleanupLogs();

        var outputBuilder = new StringBuilder();
        while (_writeQueue.TryDequeue(out var message))
        {
          outputBuilder.AppendLine(message);
        }

        if (outputBuilder.Length == 0)
        {
          return;
        }

        await File.AppendAllTextAsync(logPathFactory(), outputBuilder.ToString());
      }
      finally
      {
        _innerLock.Release();
      }

      // The pause stays outside the inner lock so an exit-time Flush waits only on file IO.
      await Task.Delay(_writeInterval);
    }
    catch (Exception ex)
    {
      Console.Error.WriteLine($"Error while trying to drain log queue.  Message: {ex.Message}");
    }
    finally
    {
      _outerLock.Release();
    }
  }

  private string FormatLogEntry(LogLevel logLevel, string category, string state, Exception? exception,
    string[] scopeStack)
  {
    var ex = exception;
    var exMessage = !string.IsNullOrWhiteSpace(exception?.Message)
      ? $"[{exception.GetType().Name}]  {exception.Message}"
      : null;

    while (ex?.InnerException is not null)
    {
      exMessage += $" | [{ex.InnerException.GetType().Name}]  {ex.InnerException.Message}";
      ex = ex.InnerException;
    }

    var entry = new StringBuilder();

    entry.Append(
      $"[{logLevel}]  " +
      $"[v{componentVersion}]  " +
      $"[Process ID: {Environment.ProcessId}]  " +
      $"[Thread ID: {Environment.CurrentManagedThreadId}]  " +
      $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}]  ");

    entry.Append(scopeStack.Length != 0
      ? $"[{category} => {string.Join(" => ", scopeStack)}]  "
      : $"[{category}]  ");

    entry.Append($"{state} ");

    if (!string.IsNullOrWhiteSpace(exMessage))
    {
      entry.Append(exMessage);
    }

    if (exception is not null)
    {
      entry.Append($"{Environment.NewLine}{exception.StackTrace}");
    }

    return entry.ToString();
  }

  private class NoopDisposable : IDisposable
  {
    public void Dispose()
    {
      _scopeStack.TryPop(out _);
    }
  }
}