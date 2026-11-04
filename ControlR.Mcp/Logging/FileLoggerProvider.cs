using System.Collections.Concurrent;

namespace ControlR.Mcp.Logging;

/// <summary>
/// Writes log lines to a daily file so a stdio server, whose stdout belongs to JSON-RPC, still leaves
/// a trail a support conversation can read.
/// </summary>
internal sealed class FileLoggerProvider(string directoryPath) : ILoggerProvider, IDisposable
{
  private readonly ConcurrentDictionary<string, FileLogger> _loggers = new(StringComparer.Ordinal);
  private readonly object _writeGate = new();
  private readonly StreamWriter? _writer = TryOpen(directoryPath);

  /// <summary>
  /// The file lines are being appended to, or null when the directory could not be created.
  /// </summary>
  public string? FilePath { get; } = Path.Combine(directoryPath, $"controlr-mcp-{DateTime.Now:yyyyMMdd}.log");

  public ILogger CreateLogger(string categoryName)
  {
    return _writer is null
      ? NoopLogger.Instance
      : _loggers.GetOrAdd(categoryName, name => new FileLogger(_writer, _writeGate, name));
  }

  public void Dispose()
  {
    lock (_writeGate)
    {
      _writer?.Dispose();
    }
  }

  private static StreamWriter? TryOpen(string directoryPath)
  {
    try
    {
      Directory.CreateDirectory(directoryPath);
      return new StreamWriter(
        new FileStream(
          Path.Combine(directoryPath, $"controlr-mcp-{DateTime.Now:yyyyMMdd}.log"),
          FileMode.Append,
          FileAccess.Write,
          FileShare.Read))
      {
        AutoFlush = true,
      };
    }
    catch (Exception)
    {
      // A log file is never worth failing the server over, and stderr is where the caller sees this.
      return null;
    }
  }

  private sealed class NoopLogger : ILogger
  {
    public static readonly NoopLogger Instance = new();

    public IDisposable? BeginScope<TState>(TState state)
      where TState : notnull
    {
      return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
      return false;
    }

    public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
    }
  }

  private sealed class FileLogger(StreamWriter writer, object writeGate, string categoryName) : ILogger
  {
    public IDisposable? BeginScope<TState>(TState state)
      where TState : notnull
    {
      return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
      return logLevel != LogLevel.None;
    }

    public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
      if (!IsEnabled(logLevel))
      {
        return;
      }

      var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {logLevel.ToString().ToUpperInvariant(),-5} " +
        $"[{categoryName}] {formatter(state, exception)}";

      if (exception is not null)
      {
        line += Environment.NewLine + exception;
      }

      lock (writeGate)
      {
        writer.WriteLine(line);
      }
    }
  }
}
