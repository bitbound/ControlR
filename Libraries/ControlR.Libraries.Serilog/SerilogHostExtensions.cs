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

  public static IHostApplicationBuilder BootstrapSerilog(
      this IHostApplicationBuilder hostBuilder,
      string logFilePath,
      TimeSpan logRetention,
      Action<LoggerConfiguration>? extraLoggerConfig = null,
      bool shared = true)
  {
    var loggerConfig = new LoggerConfiguration();
    EnableSelfLog(logFilePath);
    ApplySharedLoggerConfig(loggerConfig, logFilePath, logRetention, extraLoggerConfig, shared);
    Log.Logger = loggerConfig.CreateBootstrapLogger();
    WarnIfSinkDidNotOpen(logFilePath);
    hostBuilder.Logging.AddSerilog(Log.Logger);

    return hostBuilder;
  }

  public static IServiceCollection BootstrapSerilog(
    this IServiceCollection services,
    IConfiguration configuration,
    string logFilePath,
    TimeSpan logRetention,
    Action<LoggerConfiguration>? extraLoggerConfig = null,
    bool shared = true)
  {
    // https://github.com/serilog/serilog-aspnetcore#two-stage-initialization
    var loggerConfig = new LoggerConfiguration();
    EnableSelfLog(logFilePath);
    ApplySharedLoggerConfig(loggerConfig, logFilePath, logRetention, extraLoggerConfig, shared);
    Log.Logger = loggerConfig.CreateBootstrapLogger();
    WarnIfSinkDidNotOpen(logFilePath);

    services.AddSerilog(
      (serviceProvider, loggerConfig) =>
      {
        loggerConfig
          .ReadFrom.Configuration(configuration)
          .ReadFrom.Services(serviceProvider);

        ApplySharedLoggerConfig(loggerConfig, logFilePath, logRetention, extraLoggerConfig, shared);
      },
      preserveStaticLogger: true);

    var logsDir = Path.GetDirectoryName(logFilePath);
    if (logsDir is not null)
    {
      _ = Directory.CreateDirectory(logsDir);
    }

    return services;
  }

  // Daemon contexts (launchd, systemd, sudo) start with no TMPDIR. The shared file sink creates a
  // cross-process named mutex at sink open, and named-mutex creation on Unix throws IOException when
  // TMPDIR is unset. This is a best-effort backstop only: it runs after the runtime has already
  // resolved its temp path, so it cannot be relied on. The reliable fix is declaring TMPDIR in the
  // elevated service templates (LaunchDaemon.plist, InstallerDaemon.plist, controlr.agent.service).
  // A sink that needs no cross-process mutex should pass shared: false instead of depending on this.
  public static void EnsureUnixTempDirForSharedSinks()
  {
    if (!OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TMPDIR")))
    {
      Environment.SetEnvironmentVariable("TMPDIR", "/var/tmp");
    }
  }

  private static void ApplySharedLoggerConfig(
    LoggerConfiguration loggerConfiguration,
    string logFilePath,
    TimeSpan logRetention,
    Action<LoggerConfiguration>? extraLoggerConfig,
    bool shared)
  {
    EnsureUnixTempDirForSharedSinks();

    loggerConfiguration
            .Destructure.ToMaximumDepth(3)
            .Enrich.FromLogContext()
            .Enrich.WithThreadId()
            .WriteTo.Console(outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss} {Level:u3}] {Message:lj} {Properties}{NewLine}{Exception}")
            .WriteTo.File(logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileTimeLimit: logRetention,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj} {Properties}{NewLine}{Exception}",
                shared: shared);

    extraLoggerConfig?.Invoke(loggerConfiguration);
  }

  private static void EnableSelfLog(string logFilePath)
  {
    var selfLogPath = GetSelfLogPath(logFilePath);

    SelfLog.Enable(message => WriteDiagnostics(message, selfLogPath));
  }

  private static string GetSelfLogPath(string logFilePath)
  {
    return Path.Combine(Path.GetDirectoryName(logFilePath) ?? string.Empty, SelfLogFileName);
  }

  // The rolling sink opens its target on the first write rather than when it is built, so the check
  // has to produce a write to have anything to look at. Detection is deliberately advisory: losing
  // file logging must not also stop the process that lost it.
  private static void WarnIfSinkDidNotOpen(string logFilePath)
  {
    var selfLogPath = GetSelfLogPath(logFilePath);

    try
    {
      Log.Logger.Information("File logging starting. Path: {LogFilePath}", logFilePath);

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
        .Any(path => DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromMinutes(2));

      if (!opened)
      {
        WriteDiagnostics(
          $"No log file was opened for {logFilePath}. File logging is disabled for this process. " +
          "Check directory permissions and, on Unix, whether TMPDIR names a writable directory.",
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

    try
    {
      File.AppendAllText(selfLogPath, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff zzz} {message}{Environment.NewLine}");
    }
    catch
    {
      // Reporting a logging failure must never itself throw, and the console line above already
      // carries the message when the log directory is not writable.
    }
  }
}
