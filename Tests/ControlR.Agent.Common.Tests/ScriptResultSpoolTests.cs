using ControlR.Agent.Common.Services.Scripts;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Services.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   Pins what the spool has to guarantee on its own: a result written to disk comes back unchanged, the
///   finished file is the only name the retry pass ever reads, and a file that cannot be parsed is moved
///   aside instead of being re-read forever. The second point is the one that protects a result from a
///   drain that runs while it is still being written.
/// </summary>
public class ScriptResultSpoolTests
{
  private const string SpoolDirectory = "spool";

  [Fact]
  public async Task LoadPending_WhenAFileWillNotParse_QuarantinesItAndKeepsTheRest()
  {
    var harness = new SpoolHarness();
    var spool = harness.CreateSpool();
    var good = CreateResult();
    await spool.Save(good);

    var badPath = $"{SpoolDirectory}/deadbeef.json";
    harness.Files[badPath] = "{\"status\": ";

    var pending = await spool.LoadPending(TestContext.Current.CancellationToken);

    Assert.Single(pending);
    Assert.Equal(good.RunId, pending[0].RunId);
    Assert.True(harness.Files.ContainsKey(badPath + ".corrupt"));
    Assert.False(harness.Files.ContainsKey(badPath));
  }

  [Fact]
  public async Task LoadPending_WhenTheSpoolDirectoryDoesNotExist_ReturnsNothingWithoutListing()
  {
    var harness = new SpoolHarness();
    var spool = harness.CreateSpool(directoryExists: false);

    // The agent has never finished a script here, so there is nothing to enumerate. Reading the directory
    // anyway would throw rather than return empty.
    Assert.Empty(await spool.LoadPending(TestContext.Current.CancellationToken));
    harness.FileSystem!.Verify(x => x.GetFiles(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
  }

  [Fact]
  public async Task Remove_AfterTheServerAcceptedTheResult_DeletesTheSpooledCopy()
  {
    var harness = new SpoolHarness();
    var spool = harness.CreateSpool();
    var result = CreateResult();

    await spool.Save(result);
    spool.Remove(result.RunId);

    Assert.Empty(await spool.LoadPending(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task SaveAndLoadPending_RoundTripsEveryFieldTheServerNeeds()
  {
    var harness = new SpoolHarness();
    var spool = harness.CreateSpool();
    var result = new ScriptResultRequestDto(
      Guid.NewGuid(),
      Guid.NewGuid(),
      ScriptRunResultStatus.Failed,
      3,
      "the output",
      true,
      "the error",
      false);

    await spool.Save(result);
    var pending = await spool.LoadPending(TestContext.Current.CancellationToken);

    Assert.Single(pending);
    Assert.Equal(result, pending[0]);
  }

  [Fact]
  public async Task Save_WritesUnderASeparateNameAndMovesItOntoTheFinalPathLast()
  {
    var harness = new SpoolHarness();
    var spool = harness.CreateSpool();
    var result = CreateResult();

    await spool.Save(result);

    var finalPath = $"{SpoolDirectory}/{result.RunId}.json";
    var stagingPath = finalPath + ".tmp";

    // The drain reads "*.json", so a half-written file must never carry that name. Writing to a staging
    // name and moving it on is what makes an interrupted save invisible rather than corrupt.
    Assert.Equal(
      [($"write:{stagingPath}"), ($"restrict:{stagingPath}"), ($"move:{stagingPath}->{finalPath}")],
      harness.Log.Where(x => x.Contains(result.RunId.ToString(), StringComparison.Ordinal)).ToArray());
    Assert.False(harness.Files.ContainsKey(stagingPath));
  }

  private static ScriptResultRequestDto CreateResult()
  {
    return new ScriptResultRequestDto(
      Guid.NewGuid(),
      Guid.NewGuid(),
      ScriptRunResultStatus.Succeeded,
      0,
      "ok",
      false,
      string.Empty,
      false);
  }

  /// <summary>
  ///   A dictionary-backed <see cref="IFileSystem"/> that records each mutation, so a test can read the
  ///   order the spool performed its work in rather than only its end state.
  /// </summary>
  private sealed class SpoolHarness
  {
    private readonly List<string> _log = [];
    private readonly Mock<IOptionsAccessor> _options = new();

    public Dictionary<string, string> Files { get; } = [];
    public Mock<IFileSystem>? FileSystem { get; private set; }
    public IReadOnlyList<string> Log => _log;

    public ScriptResultSpool CreateSpool(bool directoryExists = true)
    {
      var fileSystem = new Mock<IFileSystem>();
      FileSystem = fileSystem;

      fileSystem
        .Setup(x => x.JoinPaths(It.IsAny<char>(), It.IsAny<string[]>()))
        .Returns<char, string[]>((_, parts) => string.Join('/', parts));

      fileSystem
        .Setup(x => x.DirectoryExists(SpoolDirectory))
        .Returns(directoryExists);

      fileSystem
        .Setup(x => x.FileExists(It.IsAny<string>()))
        .Returns<string>(path => Files.ContainsKey(path));

      fileSystem
        .Setup(x => x.GetFiles(SpoolDirectory, "*.json"))
        .Returns(() => Files.Keys.Where(x => x.StartsWith(SpoolDirectory + '/', StringComparison.Ordinal) && x.EndsWith(".json", StringComparison.Ordinal)).ToArray());

      fileSystem
        .Setup(x => x.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>()))
        .Returns<string, string>((path, content) =>
        {
          Files[path] = content;
          _log.Add($"write:{path}");
          return Task.CompletedTask;
        });

      fileSystem
        .Setup(x => x.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
        .Returns<string, CancellationToken>((path, _) => Task.FromResult(Files[path]));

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

      _options
        .Setup(x => x.RestrictAccess(It.IsAny<string>()))
        .Callback<string>(path => _log.Add($"restrict:{path}"));

      var pathProvider = new Mock<IFileSystemPathProvider>();
      _ = pathProvider.Setup(x => x.GetScriptResultSpoolDirectory()).Returns(SpoolDirectory);

      return new ScriptResultSpool(
        fileSystem.Object,
        pathProvider.Object,
        _options.Object,
        NullLogger<ScriptResultSpool>.Instance);
    }
  }
}
