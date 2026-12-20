using System.Runtime.Versioning;
using ControlR.Agent.Shared.Options;
using ControlR.Agent.Shared.Services;
using ControlR.Agent.Shared.Services.Windows;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.TestingUtilities.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Agent.Shared.Tests;

[SupportedOSPlatform("windows8.0")]
public class LegacyPathMigrationWindowsTests
{
  [Fact]
  public void Plan_WhenTheCurrentFormulaAnswersAnotherProgramFilesFolder_StillNamesTheVendorlessInstall()
  {
    var pathProvider = CreatePathProvider();

    // A 32-bit process on 64-bit Windows resolves the known folder to Program Files (x86), which is not
    // where the released layout wrote the install. Naming the old directory by that answer would refuse
    // the machine forever, so the vendorless case uses the released formula instead.
    pathProvider
      .Setup(x => x.GetAgentInstallDirectoryFor(null, It.IsAny<string>(), It.IsAny<string?>()))
      .Returns(@"C:\Program Files (x86)\ControlR\default");

    var sut = CreateSut(pathProvider);
    const string registeredDirectory = @"C:\Program Files\ControlR\default";

    var relocation = sut.Plan(previousPublisher: null, registeredDirectory: registeredDirectory);

    Assert.NotNull(relocation);
    Assert.Equal(registeredDirectory, relocation.InstallDirectory);
  }

  [Fact]
  public void Plan_WhenTheRegisteredDirectoryMatchesNoIdentity_ReportsNothingToMove()
  {
    var pathProvider = CreatePathProvider();
    var sut = CreateSut(pathProvider);

    var relocation = sut.Plan(
      "Acme Corp",
      @"C:\Program Files\Other Vendor\ControlR\instance-1");

    // Moving a directory this build cannot name again would mean removing files it did not write.
    Assert.Null(relocation);
  }

  [Fact]
  public void Plan_WhenTheServiceIsRegisteredAtTheVendorlessPath_NamesThatInstall()
  {
    var pathProvider = CreatePathProvider();
    var sut = CreateSut(pathProvider);

    var relocation = sut.Plan(
      previousPublisher: null,
      registeredDirectory: @"C:\Program Files\ControlR\default");

    Assert.NotNull(relocation);
    Assert.Equal(@"C:\ProgramData\ControlR\default", relocation.SettingsDirectory);
  }

  [Fact]
  public void Plan_WhenTheServiceIsRegisteredUnderThePublisherBeingReplaced_NamesThatInstall()
  {
    var pathProvider = CreatePathProvider();
    var sut = CreateSut(pathProvider);

    var relocation = sut.Plan(
      "Acme Corp",
      @"C:\Program Files\Acme_Corp\ControlR\instance-1");

    // A vendor change moves the same brand between vendor directories. Refusing it would leave the
    // device retrying an install that can never finish.
    Assert.NotNull(relocation);
    Assert.Equal(@"C:\Program Files\Acme_Corp\ControlR\instance-1", relocation.InstallDirectory);
    Assert.Equal(@"C:\ProgramData\Acme_Corp\ControlR\instance-1", relocation.SettingsDirectory);
  }

  [Fact]
  public void Plan_WhenTheVendorlessRegistrationIsNotTheReleasedShape_ReportsNothingToMove()
  {
    var pathProvider = CreatePathProvider();
    var sut = CreateSut(pathProvider);

    // The released formula wrote under the literal Program Files folder, so a vendorless registration
    // anywhere else is a layout this build did not write and must not move.
    var relocation = sut.Plan(
      previousPublisher: null,
      registeredDirectory: @"C:\Program Files (x86)\ControlR\default");

    Assert.Null(relocation);
  }

  [Fact]
  public void RemoveRelocatedInstall_LeavesTheLogHistoryOfTheInstallThatMoved()
  {
    var fileSystem = new FakeFileSystem('\\');
    var oldSettingsDirectory = @"C:\ProgramData\ControlR\default";
    var oldLogFile = $@"{oldSettingsDirectory}\Logs\ControlR.Agent\LogFile.log";
    fileSystem.AddFile($@"{oldSettingsDirectory}\appsettings.json", "{}");
    fileSystem.AddFile(oldLogFile, "history");
    fileSystem.AddDirectory(@"C:\Program Files\ControlR\default");

    var sut = CreateSut(CreatePathProvider(), fileSystem);

    sut.RemoveRelocatedInstall(
      new WindowsPathRelocation(@"C:\Program Files\ControlR\default", oldSettingsDirectory));

    Assert.False(fileSystem.DirectoryExists(@"C:\Program Files\ControlR\default"));
    Assert.False(fileSystem.FileExists($@"{oldSettingsDirectory}\appsettings.json"));

    // The settings directory is also where this brand's log history lives, and it belongs to the install
    // that moved rather than to this move.
    Assert.True(fileSystem.FileExists(oldLogFile));
  }

  [Fact]
  public async Task TryStageSettings_WhenTheMonitorNeverReloads_ContinuesWithTheStagedCopy()
  {
    const string settingsDirectory = @"C:\ProgramData\ControlR\default";
    var fileSystem = new FakeFileSystem('\\');
    fileSystem.AddFile($@"{settingsDirectory}\appsettings.json", "{}");
    var timeProvider = new FakeTimeProvider();
    var sut = CreateSut(
      CreatePathProvider(),
      fileSystem,
      Mock.Of<IOptionsMonitor<AgentAppOptions>>(),
      timeProvider);

    var staging = sut.TryStageSettings(
      new WindowsPathRelocation(@"C:\Program Files\ControlR\default", settingsDirectory));

    // The wait for the monitor is what this test spends its clock on, so nothing may finish before the
    // clock moves.
    Assert.False(staging.IsCompleted);

    timeProvider.Advance(TimeSpan.FromSeconds(31));

    // The copy is already correct on disk, so a monitor that has not reloaded must not refuse the move.
    var staged = await staging;

    Assert.True(staged);
    Assert.True(fileSystem.FileExists(@"C:\ProgramData\Bitbound\ControlR\default\appsettings.json"));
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

    // The plan asks the path formula for the directory an identity was written into, passing no instance
    // id when the registered path's last segment is the default one, so the mock has to resolve it the
    // same way.
    pathProvider
      .Setup(x => x.GetAgentInstallDirectoryFor("Acme Corp", It.IsAny<string>(), It.IsAny<string?>()))
      .Returns<string, string, string?>(
        (publisher, brand, instanceId) => $@"C:\Program Files\Acme_Corp\{brand}\{Resolve(instanceId)}");
    pathProvider
      .Setup(x => x.GetAgentInstallDirectoryFor(null, It.IsAny<string>(), It.IsAny<string?>()))
      .Returns<string, string, string?>(
        (publisher, brand, instanceId) => $@"C:\Program Files\{brand}\{Resolve(instanceId)}");
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor("Acme Corp", It.IsAny<string>(), It.IsAny<string?>()))
      .Returns<string, string, string?>(
        (publisher, brand, instanceId) => $@"C:\ProgramData\Acme_Corp\{brand}\{Resolve(instanceId)}");
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor(null, It.IsAny<string>(), It.IsAny<string?>()))
      .Returns<string, string, string?>(
        (publisher, brand, instanceId) => $@"C:\ProgramData\{brand}\{Resolve(instanceId)}");
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor("Bitbound", It.IsAny<string>(), It.IsAny<string?>()))
      .Returns<string, string, string?>(
        (publisher, brand, instanceId) => $@"C:\ProgramData\Bitbound\{brand}\{Resolve(instanceId)}");
    pathProvider
      .Setup(x => x.GetEffectiveInstanceId())
      .Returns(AppConstants.DefaultInstanceId);

    return pathProvider;
  }

  private static LegacyPathMigrationWindows CreateSut(
    Mock<IFileSystemPathProvider> pathProvider,
    IFileSystem? fileSystem = null,
    IOptionsMonitor<AgentAppOptions>? appOptions = null,
    TimeProvider? timeProvider = null)
  {
    return new LegacyPathMigrationWindows(
      timeProvider ?? TimeProvider.System,
      fileSystem ?? Mock.Of<IFileSystem>(),
      pathProvider.Object,
      Mock.Of<IOptionsAccessor>(),
      appOptions ?? CreateOptionsMonitor(),
      NullLogger<LegacyPathMigrationWindows>.Instance);
  }

  private static string Resolve(string? instanceId)
  {
    return instanceId ?? AppConstants.DefaultInstanceId;
  }
}
