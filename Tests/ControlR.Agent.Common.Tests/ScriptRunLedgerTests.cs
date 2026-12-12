using ControlR.Agent.Common.Services.Scripts;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Shared.Services.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   A started run is remembered across a restart, the marker is written under a staging name and moved
///   on last, a marker past retention is deleted, and a ledger that cannot be read refuses the run rather
///   than fail open.
/// </summary>
public class ScriptRunLedgerTests
{
  private const string LedgerDirectory = "ledger";

  [Fact]
  public void Constructor_WhenMarkersAreOlderThanRetention_DeletesThemAndKeepsFreshOnes()
  {
    var harness = new LedgerHarness();
    var freshRunId = Guid.NewGuid();
    var agedRunId = Guid.NewGuid();
    var freshPath = $"{LedgerDirectory}/{freshRunId}";
    var agedPath = $"{LedgerDirectory}/{agedRunId}";
    var agedStagingPath = $"{LedgerDirectory}/{Guid.NewGuid()}.tmp";
    harness.Files[freshPath] = string.Empty;
    harness.Files[agedPath] = string.Empty;
    harness.Files[agedStagingPath] = string.Empty;

    var agedWriteTime = harness.Time.GetLocalNow().DateTime - TimeSpan.FromDays(8);
    harness.LastWriteTimes[agedPath] = agedWriteTime;
    harness.LastWriteTimes[agedStagingPath] = agedWriteTime;

    var ledger = harness.CreateLedger();

    Assert.True(ledger.HasStarted(freshRunId));
    Assert.False(ledger.HasStarted(agedRunId));
    Assert.False(harness.Files.ContainsKey(agedPath));
    Assert.False(harness.Files.ContainsKey(agedStagingPath));
  }

  [Fact]
  public void Constructor_WhenMarkersExist_RemembersThem()
  {
    var harness = new LedgerHarness();
    var runId = Guid.NewGuid();
    harness.Files[$"{LedgerDirectory}/{runId}"] = string.Empty;

    var ledger = harness.CreateLedger();

    Assert.True(ledger.HasStarted(runId));
    Assert.False(ledger.HasStarted(Guid.NewGuid()));
  }

  [Fact]
  public void Constructor_WhenTheDirectoryDoesNotExist_DoesNotList()
  {
    var harness = new LedgerHarness();
    _ = harness.CreateLedger(directoryExists: false);

    harness.FileSystem!.Verify(x => x.GetFiles(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
  }

  [Fact]
  public async Task MarkStarted_WhenARetryLoadRecoversTheRunMarker_RefusesTheAlreadyStartedRun()
  {
    var harness = new LedgerHarness();
    var runId = Guid.NewGuid();
    harness.Files[$"{LedgerDirectory}/{runId}"] = string.Empty;
    var ledger = harness.CreateLedger(loadFailsOnce: true);

    // The startup load failed transiently, so the run is not yet remembered.
    Assert.False(ledger.HasStarted(runId));

    // The retry load recovers the prior-lifetime marker and must refuse the run, not execute it again.
    await Assert.ThrowsAsync<IOException>(() => ledger.MarkStarted(runId));
  }

  [Fact]
  public async Task MarkStarted_WhenTheLedgerCannotBeLoaded_ThrowsRatherThanFailOpen()
  {
    var harness = new LedgerHarness();
    var ledger = harness.CreateLedger(loadFails: true);
    var runId = Guid.NewGuid();

    Assert.False(ledger.HasStarted(runId));
    await Assert.ThrowsAsync<IOException>(() => ledger.MarkStarted(runId));
  }

  [Fact]
  public async Task MarkStarted_WhenTheSweepIntervalHasPassed_DeletesAgedMarkers()
  {
    var harness = new LedgerHarness();
    var ledger = harness.CreateLedger();
    var agedRunId = Guid.NewGuid();
    var agedPath = $"{LedgerDirectory}/{agedRunId}";
    harness.Files[agedPath] = string.Empty;
    harness.LastWriteTimes[agedPath] = harness.Time.GetLocalNow().DateTime - TimeSpan.FromDays(8);

    // The first mark is within the sweep interval of construction, so the aged marker survives.
    await ledger.MarkStarted(Guid.NewGuid());
    Assert.True(harness.Files.ContainsKey(agedPath));

    harness.Time.Advance(TimeSpan.FromHours(2));
    await ledger.MarkStarted(Guid.NewGuid());

    Assert.False(harness.Files.ContainsKey(agedPath));
  }

  [Fact]
  public async Task MarkStarted_WritesUnderAStagingNameAndMovesItOntoTheFinalPathLast()
  {
    var harness = new LedgerHarness();
    var ledger = harness.CreateLedger();
    var runId = Guid.NewGuid();

    await ledger.MarkStarted(runId);

    var finalPath = $"{LedgerDirectory}/{runId}";
    var stagingPath = finalPath + ".tmp";
    Assert.Equal(
      [($"write:{stagingPath}"), ($"move:{stagingPath}->{finalPath}")],
      harness.Log.Where(x => x.Contains(runId.ToString(), StringComparison.Ordinal)).ToArray());
    Assert.False(harness.Files.ContainsKey(stagingPath));
    Assert.True(ledger.HasStarted(runId));
  }

  /// <summary>
  ///   A dictionary-backed <see cref="IFileSystem"/> that records each mutation, so a test can read the
  ///   order the ledger performed its work in rather than only its end state.
  /// </summary>
  private sealed class LedgerHarness
  {
    private readonly List<string> _log = [];

    public Dictionary<string, string> Files { get; } = [];
    public Mock<IFileSystem>? FileSystem { get; private set; }

    // A path missing from this dictionary reports the fake clock, which the sweep reads as fresh.
    public Dictionary<string, DateTime> LastWriteTimes { get; } = [];

    public IReadOnlyList<string> Log => _log;
    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    public ScriptRunLedger CreateLedger(bool directoryExists = true, bool loadFails = false, bool loadFailsOnce = false)
    {
      var fileSystem = new Mock<IFileSystem>();
      FileSystem = fileSystem;

      fileSystem
        .Setup(x => x.JoinPaths(It.IsAny<char>(), It.IsAny<string[]>()))
        .Returns<char, string[]>((_, parts) => string.Join('/', parts));

      if (loadFails)
      {
        fileSystem
          .Setup(x => x.DirectoryExists(LedgerDirectory))
          .Throws(new IOException("The ledger directory cannot be read."));
      }
      else if (loadFailsOnce)
      {
        fileSystem
          .SetupSequence(x => x.DirectoryExists(LedgerDirectory))
          .Throws(new IOException("The ledger directory cannot be read."))
          .Returns(true);
      }
      else
      {
        fileSystem
          .Setup(x => x.DirectoryExists(LedgerDirectory))
          .Returns(directoryExists);
      }

      fileSystem
        .Setup(x => x.FileExists(It.IsAny<string>()))
        .Returns<string>(path => Files.ContainsKey(path));

      fileSystem
        .Setup(x => x.GetFiles(LedgerDirectory, "*"))
        .Returns(() => Files.Keys
          .Where(x => x.StartsWith(LedgerDirectory + '/', StringComparison.Ordinal))
          .ToArray());

      fileSystem
        .Setup(x => x.GetFileInfo(It.IsAny<string>()))
        .Returns<string>(path =>
        {
          var lastWriteTime = LastWriteTimes.TryGetValue(path, out var written)
            ? written
            : Time.GetLocalNow().DateTime;
          var file = new Mock<IFileSystemFile>();
          _ = file.SetupGet(x => x.LastWriteTime).Returns(lastWriteTime);
          return file.Object;
        });

      fileSystem
        .Setup(x => x.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
        .Returns<string, string, bool>((path, content, _) =>
        {
          Files[path] = content;
          _log.Add($"write:{path}");
          return Task.CompletedTask;
        });

      fileSystem
        .Setup(x => x.MoveFile(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
        .Callback<string, string, bool>((source, destination, _) =>
        {
          Files[destination] = Files[source];
          Files.Remove(source);
          _log.Add($"move:{source}->{destination}");
        });

      fileSystem
        .Setup(x => x.DeleteFile(It.IsAny<string>()))
        .Callback<string>(path => _ = Files.Remove(path));

      var pathProvider = new Mock<IFileSystemPathProvider>();
      _ = pathProvider.Setup(x => x.GetScriptRunLedgerDirectory()).Returns(LedgerDirectory);

      return new ScriptRunLedger(
        fileSystem.Object,
        pathProvider.Object,
        Time,
        NullLogger<ScriptRunLedger>.Instance);
    }
  }
}
