namespace ControlR.Web.Server.Options;

/// <summary>
/// Durable file logging for the server. Console and OTLP output are configured through the
/// standard <c>Logging</c> section and the OpenTelemetry exporter variables.
/// </summary>
public class ServerLoggingOptions
{
  /// <summary>
  /// The configuration section key for ServerLoggingOptions in appsettings.json.
  /// </summary>
  public const string SectionKey = "ServerLogging";

  /// <summary>
  /// The directory the rolling log file is written to, named <c>LogFile{date}.log</c> one per day.
  /// Leave unset to disable file logging, which is what a process that only logs to the console
  /// or OTLP had before this existed.
  /// </summary>
  public string? LogDirectory { get; init; }

  /// <summary>
  /// How long daily log files are kept before the sink deletes them.
  /// </summary>
  public TimeSpan LogRetention { get; init; } = TimeSpan.FromDays(7);
}
