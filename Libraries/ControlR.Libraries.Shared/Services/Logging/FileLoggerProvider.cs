namespace ControlR.Libraries.Shared.Services.Logging;

public class FileLoggerProvider(
  string componentVersion,
  Func<string> logPathFactory,
  TimeSpan logRetention) : ILoggerProvider
{
  public ILogger CreateLogger(string categoryName)
  {
    return new FileLogger(componentVersion, categoryName, logPathFactory, logRetention);
  }

  public void Dispose()
  {
    // Accepted lines sit in the static queue until the periodic drain reaches them. Draining here
    // keeps lines logged shortly before shutdown from dying with the process. The wait is bounded
    // so a slow or stuck append cannot hold host shutdown open.
    FileLogger.Flush(logPathFactory).Wait(TimeSpan.FromSeconds(5));
    GC.SuppressFinalize(this);
  }
}