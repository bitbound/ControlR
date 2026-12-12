using ControlR.Web.Server.Options;
using ControlR.Web.Server.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ControlR.Web.Server.Tests;

// AddServiceDefaults registers the OpenTelemetry log exporter as an ordinary ILoggerProvider, and
// BootstrapSerilog installs Serilog's own ILoggerFactory. Without forwarding, that provider stops
// receiving events, so the dashboard keeps its traces and loses its structured logs while the file
// sink keeps working. This pins the forwarding at the seam the server registers logging through.
public class ServerLoggingProviderForwardingTests
{
  [Fact]
  public void AddControlrLogging_WhenTheFileSinkIsInstalled_OtherLoggerProvidersStillReceiveEvents()
  {
    var directory = Path.Combine(Path.GetTempPath(), $"controlr-server-log-providers-{Guid.NewGuid():N}");
    var recorder = new RecordingLoggerProvider();

    try
    {
      var builder = new HostApplicationBuilder();
      _ = builder.Configuration.AddInMemoryCollection(
        new Dictionary<string, string?>
        {
          { $"{ServerLoggingOptions.SectionKey}:LogDirectory", directory }
        });

      builder.AddControlrLogging();

      // The probe arrives after the sink, the same position AddServiceDefaults registers its
      // exporter in, because the forwarded set is whatever the container holds when the factory is
      // first used.
      builder.Logging.AddProvider(recorder);

      using var host = builder.Build();
      host.Services
        .GetRequiredService<ILogger<ServerLoggingProviderForwardingTests>>()
        .LogInformation("probe event {Value}", 1);

      Assert.Single(recorder.Messages);
    }
    finally
    {
      if (Directory.Exists(directory))
      {
        Directory.Delete(directory, recursive: true);
      }
    }
  }
}

internal sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
{
  private readonly Lock _lock = new();
  private readonly List<string> _messages = [];

  public IReadOnlyList<string> Messages
  {
    get
    {
      lock (_lock)
      {
        return [.. _messages];
      }
    }
  }

  public IDisposable? BeginScope<TState>(TState state)
    where TState : notnull => null;

  public ILogger CreateLogger(string categoryName) => this;

  public void Dispose()
  {
  }

  public bool IsEnabled(LogLevel logLevel) => true;

  public void Log<TState>(
    LogLevel logLevel,
    EventId eventId,
    TState state,
    Exception? exception,
    Func<TState, Exception?, string> formatter)
  {
    lock (_lock)
    {
      _messages.Add(formatter(state, exception));
    }
  }
}
