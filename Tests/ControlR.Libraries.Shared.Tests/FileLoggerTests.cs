using ControlR.Libraries.Shared.Services.Logging;
using Microsoft.Extensions.Logging;

namespace ControlR.Libraries.Shared.Tests;

public class FileLoggerTests
{
  [Fact]
  public async Task Log_WhenTheLogPathIsUnusable_ReportsSelfFailuresOnStderrOnly()
  {
    // A consumer can log through this provider while stdout carries a protocol, as the MCP stdio
    // server does, so nothing the logger says about its own failures may be written to stdout.
    // Pointing the log path inside a regular file makes every write attempt fail.
    var root = Path.Combine(Path.GetTempPath(), $"controlr-filelogger-{Guid.NewGuid()}");
    var blocker = Path.Combine(root, "blocker.bin");
    Directory.CreateDirectory(root);
    File.WriteAllText(blocker, string.Empty);
    Func<string> logPathFactory = () => Path.Combine(blocker, "logs", "controlr-mcp.log");

    var originalOut = Console.Out;
    var originalError = Console.Error;
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();
    Console.SetOut(stdout);
    Console.SetError(stderr);
    try
    {
      var provider = new FileLoggerProvider("1.0.0-test", logPathFactory, TimeSpan.FromDays(7));
      var logger = provider.CreateLogger("test-category");
      logger.Log(LogLevel.Information, default, "hello", null, static (state, _) => state.ToString());
      await FileLogger.FlushAsync(logPathFactory);
    }
    finally
    {
      Console.SetOut(originalOut);
      Console.SetError(originalError);
    }

    try
    {
      Assert.Equal(string.Empty, stdout.ToString());
      Assert.Contains("drain log queue", stderr.ToString());
    }
    finally
    {
      Directory.Delete(root, recursive: true);
    }
  }
}
