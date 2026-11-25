using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Debugging;

namespace ControlR.Libraries.Serilog;

public static class SerilogHostExtensions
{
  // A file sink that cannot open its target reports the failure only to SelfLog, which is off by
  // default, and then goes permanently silent. Without this a process can run its whole life
  // without producing a log file and say nothing about it.
  private const string SelfLogFileName = "ControlR.SelfLog.txt";

  // A sink that fails permanently writes to SelfLog once per event, measured at ~133 bytes per
  // event on Serilog.Sinks.File 7.0.0. The cap keeps an unwritable log directory from turning this
  // diagnostic into an unbounded file on the volume that just failed.
  private const long SelfLogMaxBytes = 1024 * 1024;

  // SelfLog has to survive the failure it exists to report. When the log directory itself is the
  // failure, a diagnostic written beside the log file cannot land either, and a process detached
  // under launchd or systemd has no console to fall back on. This destination does not share the
  // log root's fate. Temp directories were rejected because a systemd unit with PrivateTmp gives
  // the service a private /tmp that is discarded when it exits.
  private static readonly string? _selfLogFallbackPath = GetSelfLogFallbackPath();
  private static readonly object _selfLogWriteLock = new();

  private static int _selfLogTruncationAnnounced;

  public static IHostApplicationBuilder BootstrapSerilog(
      this IHostApplicationBuilder hostBuilder,
      string logFilePath,
      TimeSpan logRetention,
      Action<LoggerConfiguration>? extraLoggerConfig = null)
  {
    var loggerConfig = new LoggerConfiguration();
    EnableSelfLog(logFilePath);
    ApplySharedLoggerConfig(loggerConfig, logFilePath, logRetention, extraLoggerConfig);
    Log.Logger = loggerConfig.CreateBootstrapLogger();
    WarnIfSinkDidNotOpen(Log.Logger, logFilePath);
    hostBuilder.Logging.AddSerilog(Log.Logger);

    return hostBuilder;
  }

  // writeConsoleSink: set to false when the host already writes every log event to the console
  // itself, as ASP.NET Core does. The shared console sink would otherwise print each event twice.
  public static IServiceCollection BootstrapSerilog(
    this IServiceCollection services,
    IConfiguration configuration,
    string logFilePath,
    TimeSpan logRetention,
    Action<LoggerConfiguration>? extraLoggerConfig = null,
    bool writeConsoleSink = true,
    bool writeToProviders = false)
  {
    EnableSelfLog(logFilePath);

    // The sink is installed exactly once, by the factory below. A static bootstrap logger writing to
    // the same file would open it a second time, and the second open loses the name to a numbered
    // sibling, so an operator gets a second log file holding only the startup probe.
    var probeConfig = new LoggerConfiguration();
    ApplySharedLoggerConfig(probeConfig, logFilePath, logRetention, extraLoggerConfig, writeConsoleSink);

    // The check below reports a missing directory as a dead sink, so the directory has to exist by the
    // time it runs rather than relying on the file sink to create it as a side effect of first write.
    var logsDir = Path.GetDirectoryName(logFilePath);
    if (logsDir is not null)
    {
      _ = Directory.CreateDirectory(logsDir);
    }

    using (var probeLogger = probeConfig.CreateLogger())
    {
      WarnIfSinkDidNotOpen(probeLogger, logFilePath);
    }

    // This AddSerilog overload installs Serilog's own ILoggerFactory, which takes the pipeline away
    // from every provider registered with Microsoft.Extensions.Logging. Those providers then see
    // nothing, because the framework factory that would have fed them is no longer resolved.
    // writeToProviders makes Serilog forward to them, which a host needs when it registered a
    // provider of its own, such as the OpenTelemetry log exporter that feeds the Aspire dashboard.
    services.AddSerilog(
      (serviceProvider, loggerConfig) =>
      {
        loggerConfig
          .ReadFrom.Configuration(configuration)
          .ReadFrom.Services(serviceProvider);

        ApplySharedLoggerConfig(loggerConfig, logFilePath, logRetention, extraLoggerConfig, writeConsoleSink);
      },
      writeToProviders: writeToProviders);

    return services;
  }

  // Appends open with FileShare.Read, so a colliding writer throws a sharing violation. The other
  // writer holds the file for microseconds, so a short retry lands the line instead of dropping it.
  private static void AppendSelfLog(string path, string text)
  {
    for (var attempt = 0; ; attempt++)
    {
      try
      {
        File.AppendAllText(path, text);
        return;
      }
      catch (IOException) when (attempt < 2)
      {
        Thread.Sleep(10);
      }
    }
  }

  private static void ApplySharedLoggerConfig(
    LoggerConfiguration loggerConfiguration,
    string logFilePath,
    TimeSpan logRetention,
    Action<LoggerConfiguration>? extraLoggerConfig,
    bool writeConsoleSink = true)
  {
    loggerConfiguration
            .Destructure.ToMaximumDepth(3)
            .Enrich.FromLogContext()
            .Enrich.WithThreadId();

    if (writeConsoleSink)
    {
      loggerConfiguration.WriteTo.Console(outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss} {Level:u3}] {Message:lj} {Properties}{NewLine}{Exception}");
    }

    loggerConfiguration
            // Every log file here has exactly one writer process. Shared mode exists to coordinate
            // concurrent writers with a cross-process named mutex, which is an extra way for the
            // sink to fail open in elevated contexts. Readers are unaffected by this either way.
            .WriteTo.File(logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileTimeLimit: logRetention,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj} {Properties}{NewLine}{Exception}");

    extraLoggerConfig?.Invoke(loggerConfiguration);
  }

  private static void EnableSelfLog(string logFilePath)
  {
    var selfLogPath = GetSelfLogPath(logFilePath);

    SelfLog.Enable(message => WriteDiagnostics(message, selfLogPath));
  }

  private static string? GetSelfLogFallbackPath()
  {
    var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    return string.IsNullOrEmpty(appDataPath)
      ? null
      : Path.Combine(appDataPath, "ControlR", SelfLogFileName);
  }

  private static string GetSelfLogPath(string logFilePath)
  {
    return Path.Combine(Path.GetDirectoryName(logFilePath) ?? string.Empty, SelfLogFileName);
  }

  // The sink may roll to a numbered sibling when the base name is locked, so scan every matching
  // file's tail for the marker rather than trusting one exact name or a write timestamp.
  private static bool TailContains(string path, string probe)
  {
    try
    {
      using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
      var length = (int)Math.Min(stream.Length, 8192);
      stream.Seek(-length, SeekOrigin.End);
      var buffer = new byte[length];
      _ = stream.Read(buffer, 0, length);
      return Encoding.UTF8.GetString(buffer).Contains(probe, StringComparison.Ordinal);
    }
    catch (IOException)
    {
      return false;
    }
    catch (UnauthorizedAccessException)
    {
      return false;
    }
  }

  private static bool TryWriteDiagnostics(string message, string selfLogPath, bool createParentDirectory)
  {
    lock (_selfLogWriteLock)
    {
      try
      {
        var selfLogFile = new FileInfo(selfLogPath);
        if (selfLogFile.Exists && selfLogFile.Length >= SelfLogMaxBytes)
        {
          // Flag only after the notice lands. Concurrent callbacks can make an append lose a sharing
          // violation, and a flag set beforehand would leave the file capped with no marker.
          if (Volatile.Read(ref _selfLogTruncationAnnounced) == 0)
          {
            AppendSelfLog(
              selfLogPath,
              $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff zzz} SelfLog output capped at {SelfLogMaxBytes} bytes.{Environment.NewLine}");
            Interlocked.Exchange(ref _selfLogTruncationAnnounced, 1);
          }

          return true;
        }

        if (createParentDirectory && selfLogFile.DirectoryName is { } parentDirectory)
        {
                  Directory.CreateDirectory(parentDirectory);
        }

        AppendSelfLog(selfLogPath, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff zzz} {message}{Environment.NewLine}");

        return true;
      }
      catch
      {
        // Reporting a logging failure must never itself throw, and the console line above already
        // carries the message when neither destination is writable.
        return false;
      }
    }
  }

  // The rolling sink opens its target on the first write rather than when it is built, so the check
  // has to produce a write to have anything to look at. Detection is deliberately advisory: losing
  // file logging must not also stop the process that lost it.
  private static void WarnIfSinkDidNotOpen(ILogger logger, string logFilePath)
  {
    var selfLogPath = GetSelfLogPath(logFilePath);

    try
    {
      // A unique marker proves this process's sink wrote, not a sibling file or a recent prior run.
      var probe = Guid.NewGuid().ToString("N");
      logger.Information("File logging starting. Path: {LogFilePath}. Probe: {Probe}", logFilePath, probe);

      var logsDir = Path.GetDirectoryName(logFilePath);
      if (string.IsNullOrEmpty(logsDir) || !Directory.Exists(logsDir))
      {
        WriteDiagnostics($"The log directory does not exist after building the sink: {logsDir}", selfLogPath);
        return;
      }

      var fileName = Path.GetFileName(logFilePath);
      var prefix = Path.GetFileNameWithoutExtension(fileName);
      var extension = Path.GetExtension(fileName);
      var opened = Directory.EnumerateFiles(logsDir, prefix + "*" + extension)
        .Any(path => TailContains(path, probe));

      if (!opened)
      {
        WriteDiagnostics(
          $"No log file was opened for {logFilePath}. File logging is disabled for this process. " +
          "Check that the log directory exists and is writable by this process.",
          selfLogPath);
      }
    }
    catch (Exception ex)
    {
      WriteDiagnostics($"Failed to verify that the file sink opened: {ex}", selfLogPath);
    }
  }

  private static void WriteDiagnostics(string message, string selfLogPath)
  {
    Console.Error.WriteLine(message);

    if (TryWriteDiagnostics(message, selfLogPath, createParentDirectory: false))
    {
      return;
    }

    if (_selfLogFallbackPath is not null)
    {
      _ = TryWriteDiagnostics(message, _selfLogFallbackPath, createParentDirectory: true);
    }
  }
}
