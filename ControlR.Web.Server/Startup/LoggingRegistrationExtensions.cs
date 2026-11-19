using ControlR.Libraries.DataRedaction;
using ControlR.Libraries.Serilog;

namespace ControlR.Web.Server.Startup;

public static class LoggingRegistrationExtensions
{
  public static void AddControlrLogging(this IHostApplicationBuilder hostBuilder)
  {
    hostBuilder.Services.Configure<ServerLoggingOptions>(
      hostBuilder.Configuration.GetSection(ServerLoggingOptions.SectionKey));

    hostBuilder.Logging.AddConfiguration(hostBuilder.Configuration.GetSection("Logging"));
    hostBuilder.Services.AddStarRedactor();

    // The file sink has to reach the disk through the Microsoft.Extensions.Logging pipeline, which is
    // what BootstrapSerilog does. UseSerilog() instead would replace ILoggerFactory, and the option
    // values that AddStarRedactor classifies would be written to disk in the clear.
    var serverLoggingOptions = hostBuilder.Configuration
      .GetSection(ServerLoggingOptions.SectionKey)
      .Get<ServerLoggingOptions>() ?? new ServerLoggingOptions();

    if (!string.IsNullOrWhiteSpace(serverLoggingOptions.LogDirectory))
    {
      // ASP.NET Core already writes every log event to the console, so the shared console sink is
      // turned off to keep each event on stdout exactly once.
      hostBuilder.Services.BootstrapSerilog(
        hostBuilder.Configuration,
        Path.Combine(serverLoggingOptions.LogDirectory, "LogFile.log"),
        serverLoggingOptions.LogRetention,
        writeConsoleSink: false);
    }
  }
}
