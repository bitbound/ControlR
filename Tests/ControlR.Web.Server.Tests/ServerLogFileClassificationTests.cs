using ControlR.Libraries.DataRedaction;
using ControlR.Libraries.Serilog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControlR.Web.Server.Tests;

// The server's file sink has to reach the disk through the Microsoft.Extensions.Logging pipeline,
// because that is where a classified value is supposed to be handled before anything writes it.
// BootstrapSerilog installs Serilog's own ILoggerFactory to get there, which is also why the server
// forwards that factory's events on to the other registered providers instead of starving them.
public class ServerLogFileClassificationTests
{
  [Fact]
  public async Task ClassifiedValue_NeverReachesTheFileInPlaintext()
  {
    var directory = Path.Combine(Path.GetTempPath(), $"controlr-server-log-{Guid.NewGuid():N}");
    var classifiedSecret = $"classified-secret-{Guid.NewGuid():N}";
    var ordinaryValue = $"ordinary-value-{Guid.NewGuid():N}";

    try
    {
      var services = new ServiceCollection();
      services.AddLogging();
      services.AddStarRedactor();
      services.AddSingleton<CredentialLogWriter>();
      services.BootstrapSerilog(
        new ConfigurationBuilder().Build(),
        Path.Combine(directory, "LogFile.log"),
        TimeSpan.FromDays(1),
        writeConsoleSink: false);

      using (var provider = services.BuildServiceProvider())
      {
        var writer = provider.GetRequiredService<CredentialLogWriter>();
        writer.LogOfferedCredential(classifiedSecret);
        writer.LogPlainGenerated(ordinaryValue);
      }

      var logFile = Assert.Single(Directory.EnumerateFiles(directory, "LogFile*.log"));
      var content = await ReadWhileSinkStillOwnsItAsync(logFile);

      // Proves the sink really renders values, so the assertion below cannot pass by writing nothing.
      Assert.Contains(ordinaryValue, content);

      // Measured, not assumed: the classified value is left out of the line entirely rather than
      // replaced with the redactor's stars, and it stays absent with AddStarRedactor() removed as
      // well. What this pins is that it never lands in the clear, which is the property that has to
      // hold for a file an operator hands to support.
      Assert.DoesNotContain(classifiedSecret, content);
    }
    finally
    {
      if (Directory.Exists(directory))
      {
        Directory.Delete(directory, recursive: true);
      }
    }
  }

  // The sink keeps the file open, so a plain read would fail on the sharing check rather than on the
  // assertion being tested here.
  private static async Task<string> ReadWhileSinkStillOwnsItAsync(string path)
  {
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    using var reader = new StreamReader(stream);

    return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
  }
}

// Carries the classification the way production code would, on the log method's own parameter, which is
// what marks the value for the redactor registered against the protected classification.
internal sealed partial class CredentialLogWriter
{
  private readonly ILogger<CredentialLogWriter> _logger;

  public CredentialLogWriter(ILogger<CredentialLogWriter> logger)
  {
    _logger = logger;
  }

  [LoggerMessage(LogLevel.Information, "Credential {Credential} was offered.")]
  public partial void LogOfferedCredential([ProtectedDataClassification] string credential);

  [LoggerMessage(LogLevel.Information, "Ordinary value {Value} was offered.")]
  public partial void LogPlainGenerated(string value);
}
