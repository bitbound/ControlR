using ControlR.Agent.Shared.Services;
using ControlR.Agent.Shared.Options;
using ControlR.Agent.Shared.Services.Base;
using ControlR.Libraries.TestingUtilities.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Agent.Shared.Tests;

public class LegacyPathMigrationUnixTests
{
  [Fact]
  public void RemoveRelocatedInstall_LeavesWhatThisMoveDidNotCarry()
  {
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile("/etc/controlr/instance-1/appsettings.json", "{}");
    fileSystem.AddFile("/etc/controlr/instance-1/settings.json", "{}");
    fileSystem.AddDirectory("/usr/local/bin/ControlR/instance-1");
    var sut = CreateSut(fileSystem, CreatePathProvider(), new Mock<IOptionsAccessor>());

    sut.RemoveRelocatedInstall(CreateRelocation());

    Assert.False(fileSystem.DirectoryExists("/usr/local/bin/ControlR/instance-1"));
    Assert.False(fileSystem.FileExists("/etc/controlr/instance-1/appsettings.json"));

    // The desktop client keeps its own settings in the agent's settings directory. That file belongs to the
    // install that moved rather than to this move, so it stays.
    Assert.True(fileSystem.FileExists("/etc/controlr/instance-1/settings.json"));
  }

  [Fact]
  public async Task TryStageSettings_WhenTheCarriedCopyAlreadyExists_SucceedsWithoutCopying()
  {
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile("/etc/bitbound/controlr/instance-1/appsettings.json", "{}");
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateSut(fileSystem, CreatePathProvider(), optionsAccessor);

    var result = await sut.TryStageSettings(CreateRelocation());

    Assert.True(result.IsSuccess);
    optionsAccessor.Verify(x => x.RestrictAccess(It.IsAny<string>()), Times.Never);
  }

  [Fact]
  public async Task TryStageSettings_WhenTheLegacySettingsFileExists_CopiesItWithTheRunningInstallRestrictions()
  {
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile("/etc/controlr/instance-1/appsettings.json", "{}");
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateSut(fileSystem, CreatePathProvider(), optionsAccessor);

    var result = await sut.TryStageSettings(CreateRelocation());

    Assert.True(result.IsSuccess);
    Assert.True(fileSystem.FileExists("/etc/bitbound/controlr/instance-1/appsettings.json"));

    // The copy carries the device signing key in plaintext, and a copy arrives with whatever the host's
    // umask allows rather than with the restrictions the running install put on the original. The path is
    // joined the way the code under test joins it, because the separator differs by build host.
    optionsAccessor.Verify(
      x => x.RestrictAccess(Path.Join("/etc/bitbound/controlr/instance-1", "appsettings.json")),
      Times.Once);
  }

  [Fact]
  public async Task TryStageSettings_WhenTheLegacySettingsFileIsAbsent_FailsWithoutWritingAnything()
  {
    var fileSystem = new FakeFileSystem('/');
    var sut = CreateSut(fileSystem, CreatePathProvider(), new Mock<IOptionsAccessor>());

    var result = await sut.TryStageSettings(CreateRelocation());

    // Without the signing key the relocated install would register a new device, and the old record
    // could never authenticate again, so the move is refused rather than attempted.
    Assert.False(result.IsSuccess);
    Assert.False(fileSystem.DirectoryExists("/etc/bitbound/controlr/instance-1"));
  }

  [Fact]
  public async Task TryStageSettings_WhenTheMonitorNeverReloads_ContinuesWithTheStagedCopy()
  {
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile("/etc/controlr/instance-1/appsettings.json", "{}");
    var timeProvider = new FakeTimeProvider();
    var sut = CreateSut(
      fileSystem,
      CreatePathProvider(),
      new Mock<IOptionsAccessor>(),
      Mock.Of<IOptionsMonitor<AgentAppOptions>>(),
      timeProvider);

    var staging = sut.TryStageSettings(CreateRelocation());

    // The wait for the monitor is what this test spends its clock on, so nothing may finish before the
    // clock moves.
    Assert.False(staging.IsCompleted);

    timeProvider.Advance(TimeSpan.FromSeconds(31));

    // The copy is already correct on disk, so a monitor that has not reloaded must not refuse the move.
    var result = await staging;

    Assert.True(result.IsSuccess);
    Assert.True(fileSystem.FileExists("/etc/bitbound/controlr/instance-1/appsettings.json"));
  }

  private static IOptionsMonitor<AgentAppOptions> CreateOptionsMonitor()
  {
    var monitor = new Mock<IOptionsMonitor<AgentAppOptions>>();

    monitor
      .Setup(x => x.OnChange(It.IsAny<Action<AgentAppOptions, string?>>()))
      .Callback<Action<AgentAppOptions, string?>>(listener => listener(new AgentAppOptions(), null))
      .Returns((IDisposable?)null);

    return monitor.Object;
  }

  private static Mock<IFileSystemPathProvider> CreatePathProvider()
  {
    var pathProvider = new Mock<IFileSystemPathProvider>();
    pathProvider
      .Setup(x => x.GetEffectiveInstanceId())
      .Returns("instance-1");
    pathProvider
      .Setup(x => x.GetAgentInstallDirectoryFor(null, It.IsAny<string>(), It.IsAny<string?>()))
      .Returns("/usr/local/bin/ControlR/instance-1");
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor(null, It.IsAny<string>(), It.IsAny<string?>()))
      .Returns("/etc/controlr/instance-1");
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor("Bitbound", It.IsAny<string>(), It.IsAny<string?>()))
      .Returns("/etc/bitbound/controlr/instance-1");
    return pathProvider;
  }

  private static UnixPathRelocation CreateRelocation()
  {
    return new UnixPathRelocation(
      "/usr/local/bin/ControlR/instance-1",
      "/etc/controlr/instance-1");
  }

  private static LegacyPathMigrationUnix CreateSut(
    FakeFileSystem fileSystem,
    Mock<IFileSystemPathProvider> pathProvider,
    Mock<IOptionsAccessor> optionsAccessor,
    IOptionsMonitor<AgentAppOptions>? appOptions = null,
    TimeProvider? timeProvider = null)
  {
    return new LegacyPathMigrationUnix(
      timeProvider ?? TimeProvider.System,
      fileSystem,
      pathProvider.Object,
      optionsAccessor.Object,
      appOptions ?? CreateOptionsMonitor(),
      NullLogger<LegacyPathMigrationUnix>.Instance);
  }
}
