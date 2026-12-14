namespace ControlR.Libraries.Analyzers.Tests;

public class WallClockAnalyzerTests
{
  [Fact]
  public async Task Analyze_WhenSourceReadsTheHostClock_ReportsEveryRead()
  {
    const string source = """
      using System;

      class Probe
      {
        void M(TimeProvider provider, DateTimeOffset offset)
        {
          _ = DateTime.Now;
          _ = DateTime.UtcNow;
          _ = DateTime.Today;
          _ = DateTimeOffset.Now;
          _ = DateTimeOffset.UtcNow;
          _ = offset.LocalDateTime;
          _ = TimeZoneInfo.Local;
          _ = TimeProvider.System;
          _ = provider.GetUtcNow();
        }
      }
      """;

    var diagnostics = await AnalyzerHarness.GetDiagnosticsAsync(new WallClockAnalyzer(), source);

    Assert.Equal([7, 8, 9, 10, 11, 12, 13, 14], AnalyzerHarness.FlaggedLines(diagnostics));
    Assert.All(diagnostics, diagnostic => Assert.Equal("CR0001", diagnostic.Id));
  }
}
