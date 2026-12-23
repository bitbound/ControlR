using System.Net;
using ControlR.Agent.Shared.Interfaces;
using ControlR.Agent.Shared.Models;
using ControlR.Agent.Shared.Options;
using ControlR.Agent.Shared.Services;
using ControlR.Agent.Shared.Services.Base;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Branding;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Shared.Primitives;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.Shared.Services.Processes;
using ControlR.Libraries.TestingUtilities.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace ControlR.Agent.Shared.Tests;

public class AgentInstallerBaseTests
{
  private const string LegacySettingsDirectory = "/etc/controlr/default";
  private const string ThisInstallSettingsPath = "/etc/bitbound/controlr/default/appsettings.json";

  private static readonly Uri _serverUri = new("https://controlr.example.com");

  [Theory]
  [InlineData(HttpStatusCode.NotFound, "[Status: 404] Key not found", InstallerExitCodes.InstallerKeyNotFound)]
  [InlineData(HttpStatusCode.Unauthorized, "[Status: 401] Invalid key secret", InstallerExitCodes.InstallerKeyInvalidSecret)]
  [InlineData(HttpStatusCode.Forbidden, "[Status: 403] Key has been revoked", InstallerExitCodes.InstallerKeyRevoked)]
  [InlineData(HttpStatusCode.Forbidden, "[Status: 403] Key has been revoked and its agents are being uninstalled", InstallerExitCodes.InstallerKeyRevoked)]
  [InlineData(HttpStatusCode.BadRequest, "[Status: 400] Key has expired", InstallerExitCodes.InstallerKeyExpired)]
  [InlineData(HttpStatusCode.BadRequest, "[Status: 400] Key has no allowed installs remaining", InstallerExitCodes.InstallerKeyExhausted)]
  [InlineData(HttpStatusCode.BadRequest, "[Status: 400] Device already exists in another tenant.", InstallerExitCodes.DeviceCreationFailed)]
  [InlineData(HttpStatusCode.InternalServerError, "[Status: 500] Unhandled exception.", InstallerExitCodes.DeviceCreationFailed)]
  public void ClassifyDeviceCreationFailure_MapsServerStatusAndReasonToExitCode(
    HttpStatusCode statusCode,
    string reason,
    int expectedExitCode)
  {
    var result = AgentInstallerBase.ClassifyDeviceCreationFailure(ApiResult.Fail(reason, statusCode));

    Assert.Equal(expectedExitCode, result);
  }

  [Fact]
  public void GetInstanceInstallDirectory_WhenInstanceIdMissing_UsesDefaultSubdirectory()
  {
    var result = TestAgentInstaller.GetInstallDirectoryForTest(@"C:\Program Files\ControlR", instanceId: null);

    Assert.Equal(Path.Combine(@"C:\Program Files\ControlR", AppConstants.DefaultInstanceId), result);
  }

  [Fact]
  public async Task RetirePreviousBrand_WhenOnlyThePublisherDiffers_LeavesTheReplacedInstallServiceAlone()
  {
    const string previousPublisher = "Acme Corp";
    var previousInstallDirectory = "/usr/local/bin/acme_corp/controlr/default";
    var previousSettingsDirectory = "/etc/acme_corp/controlr/default";
    var fileSystem = new FakeFileSystem('/');
    var processManager = new Mock<IProcessManager>();
    var pathProvider = new Mock<IFileSystemPathProvider>();

    fileSystem.AddFile($"{previousInstallDirectory}/ControlR.Agent", []);
    fileSystem.AddDirectory(previousSettingsDirectory);

    pathProvider.Setup(x => x.GetEffectiveInstanceId()).Returns(AppConstants.DefaultInstanceId);
    pathProvider
      .Setup(x => x.GetAgentInstallDirectoryFor(previousPublisher, BrandingConstants.BrandName, null))
      .Returns(previousInstallDirectory);
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor(previousPublisher, BrandingConstants.BrandName, null))
      .Returns(previousSettingsDirectory);

    var sut = CreateInstaller(fileSystem, processManager.Object, pathProvider.Object);

    var result = await sut.RetirePreviousBrand(previousPublisher, BrandingConstants.BrandName, previousInstanceId: null);

    // Only the directories carry the publisher, so this install and the one being replaced were
    // registered under the same service name. Running the replaced binary's uninstall would remove the
    // service this install just took over, so that install goes by deleting its files.
    Assert.True(result.IsSuccess);
    processManager.Verify(
      x => x.StartAndWaitForExit(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<TimeSpan>()),
      Times.Never);
    Assert.False(fileSystem.DirectoryExists(previousInstallDirectory));
    Assert.False(fileSystem.DirectoryExists(previousSettingsDirectory));
  }

  [Fact]
  public void StopProcesses_KillsOnlyProcessesForCurrentInstallDirectory()
  {
    var currentAgentProcessId = Environment.ProcessId;
    var targetAgentPath = @"C:\Program Files\ControlR\default\ControlR.Agent.exe";
    var targetDesktopClientPath = @"C:\Program Files\ControlR\default\DesktopClient\ControlR.DesktopClient.exe";
    var matchingAgent = CreateProcess(101, targetAgentPath);
    var currentAgent = CreateProcess(currentAgentProcessId, targetAgentPath);
    var otherAgent = CreateProcess(102, @"C:\Program Files\ControlR\other-instance\ControlR.Agent.exe");
    var matchingDesktop = CreateProcess(201, targetDesktopClientPath);
    var otherDesktop = CreateProcess(202, @"C:\Program Files\ControlR\other-instance\DesktopClient\ControlR.DesktopClient.exe");
    var processManager = new Mock<IProcessManager>();

    processManager
      .Setup(x => x.GetProcessesByName("ControlR.Agent"))
      .Returns([matchingAgent.Object, currentAgent.Object, otherAgent.Object]);

    processManager
      .Setup(x => x.GetProcessesByName("ControlR.DesktopClient"))
      .Returns([matchingDesktop.Object, otherDesktop.Object]);

    var systemEnvironment = new Mock<ISystemEnvironment>();
    systemEnvironment.SetupGet(x => x.ProcessId).Returns(currentAgentProcessId);

    var sut = new TestAgentInstaller(processManager.Object, systemEnvironment.Object);

    var result = sut.StopProcessesForTest(targetAgentPath, targetDesktopClientPath);

    Assert.True(result.IsSuccess);
    matchingAgent.Verify(x => x.Kill(), Times.Once);
    currentAgent.Verify(x => x.Kill(), Times.Never);
    otherAgent.Verify(x => x.Kill(), Times.Never);
    matchingDesktop.Verify(x => x.Kill(), Times.Once);
    otherDesktop.Verify(x => x.Kill(), Times.Never);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenADeviceIdArrivesOnTheCommandLine_TakesNoIdentityFromDisk()
  {
    var requestedDeviceId = new Guid("2f1c9a54-6d3e-4b18-9a7c-5e0d3b6f8c21");
    const string stagedPrivateKey = "c3RhZ2VkLXNpZ25pbmcta2V5";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, StagedSettings(new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44"), stagedPrivateKey));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: requestedDeviceId);

    // The caller named the device, so the file on disk is not consulted and the key written beside
    // another device's ID does not land next to this one.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == requestedDeviceId && o.PrivateKey == null)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenNoCandidateCanBeParsed_MintsANewIdentityWithoutBlockingTheInstall()
  {
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, "{ this is not json");
    fileSystem.AddFile($"{LegacySettingsDirectory}/appsettings.json", "{ neither is this");
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    optionsAccessor.Verify(
      x => x.UpdateAppOptions(It.Is<AgentAppOptions>(o => o.DeviceId != Guid.Empty)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenNoReachableSettingsFileCarriesAnIdentity_GeneratesANewDeviceId()
  {
    var fileSystem = new FakeFileSystem('/');
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    optionsAccessor.Verify(
      x => x.UpdateAppOptions(It.Is<AgentAppOptions>(o => o.DeviceId != Guid.Empty)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenOnlyThePublisherlessSettingsFileCarriesAnIdentity_WritesThatIdentity()
  {
    var stagedDeviceId = new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44");
    const string stagedPrivateKey = "c3RhZ2VkLXNpZ25pbmcta2V5";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile($"{LegacySettingsDirectory}/appsettings.json", StagedSettings(stagedDeviceId, stagedPrivateKey));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // A build from before the publisher became a directory staged these settings one directory up, and
    // this build looks for them under the publisher.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == stagedDeviceId && o.PrivateKey == stagedPrivateKey)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenTheFirstCandidateCannotBeParsed_TakesTheIdentityFromTheCandidateThatCanBe()
  {
    var stagedDeviceId = new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44");
    const string stagedPrivateKey = "c3RhZ2VkLXNpZ25pbmcta2V5";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, "{ this is not json");
    fileSystem.AddFile($"{LegacySettingsDirectory}/appsettings.json", StagedSettings(stagedDeviceId, stagedPrivateKey));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // Giving up on the scan at an unreadable file in this install's own directory would throw away the
    // identity the older build left behind.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == stagedDeviceId && o.PrivateKey == stagedPrivateKey)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenTheFirstCandidateCarriesNoKey_TakesTheIdentityFromTheCandidateThatDoes()
  {
    var stagedDeviceId = new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44");
    const string stagedPrivateKey = "c3RhZ2VkLXNpZ25pbmcta2V5";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, StagedSettings(stagedDeviceId, privateKey: null));
    fileSystem.AddFile($"{LegacySettingsDirectory}/appsettings.json", StagedSettings(stagedDeviceId, stagedPrivateKey));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // Stopping at the first file that names a device would leave no key on disk, and the agent bootstraps
    // a new keypair the server has never been told about rather than authenticating as this device.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == stagedDeviceId && o.PrivateKey == stagedPrivateKey)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenTheFirstCandidateNamesNoDevice_TakesTheIdentityFromTheCandidateThatDoes()
  {
    var stagedDeviceId = new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44");
    const string stagedPrivateKey = "c3RhZ2VkLXNpZ25pbmcta2V5";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, StagedSettings(Guid.Empty, "c3RyYXkta2V5"));
    fileSystem.AddFile($"{LegacySettingsDirectory}/appsettings.json", StagedSettings(stagedDeviceId, stagedPrivateKey));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // A key with no device beside it names no identity, and adopting it would leave the agent holding a
    // key the server has never seen while a new device ID is minted for it.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == stagedDeviceId && o.PrivateKey == stagedPrivateKey)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenTheMonitorBoundAnIdentity_TakesNoIdentityFromDisk()
  {
    var boundDeviceId = new Guid("2f1c9a54-6d3e-4b18-9a7c-5e0d3b6f8c21");
    const string boundPrivateKey = "Ym91bmQtc2lnbmluZy1rZXk";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile($"{LegacySettingsDirectory}/appsettings.json", StagedSettings(new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44"), "c3RhZ2VkLXNpZ25pbmcta2V5"));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var boundOptions = new AgentAppOptions { DeviceId = boundDeviceId, PrivateKey = boundPrivateKey };
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object, boundOptions);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // The monitor holds the identity this install already authenticates with, so a file an older build
    // left behind cannot take it over.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == boundDeviceId && o.PrivateKey == boundPrivateKey)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenTheMonitorBoundNothingButTheSettingsFileCarriesAnIdentity_WritesThatIdentity()
  {
    var stagedDeviceId = new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44");
    const string stagedPrivateKey = "c3RhZ2VkLXNpZ25pbmcta2V5";
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, StagedSettings(stagedDeviceId, stagedPrivateKey));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // The replaced install copied this file into place after the host bound its options, so the identity
    // this device authenticates with is on disk and not in the monitor. Minting one here leaves the
    // existing device unable to sign again.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(
        It.Is<AgentAppOptions>(o => o.DeviceId == stagedDeviceId && o.PrivateKey == stagedPrivateKey)),
      Times.Once);
  }

  [Fact]
  public async Task UpdateAppSettings_WhenTheOnlySettingsFileCarriesNoKey_RecoversThatDeviceId()
  {
    var stagedDeviceId = new Guid("8a3a1d9e-4c1b-4b6f-9d2a-7f0c5b8e1a44");
    var fileSystem = new FakeFileSystem('/');
    fileSystem.AddFile(ThisInstallSettingsPath, StagedSettings(stagedDeviceId, privateKey: null));
    var optionsAccessor = new Mock<IOptionsAccessor>();
    var sut = CreateIdentityInstaller(fileSystem, CreatePathProvider(), optionsAccessor.Object);

    await sut.UpdateAppSettingsForTest(_serverUri, tenantId: null, deviceId: null);

    // The server knows this device by its ID, so the ID is kept and the agent bootstraps a keypair for it
    // rather than registering a device the server has never seen.
    optionsAccessor.Verify(
      x => x.UpdateAppOptions(It.Is<AgentAppOptions>(o => o.DeviceId == stagedDeviceId)),
      Times.Once);
  }

  private static TestAgentInstaller CreateIdentityInstaller(
    IFileSystem fileSystem,
    IFileSystemPathProvider pathProvider,
    IOptionsAccessor optionsAccessor,
    AgentAppOptions? boundOptions = null)
  {
    var appOptions = new Mock<IOptionsMonitor<AgentAppOptions>>();
    appOptions.SetupGet(x => x.CurrentValue).Returns(boundOptions ?? new AgentAppOptions());

    return new TestAgentInstaller(
      Mock.Of<IProcessManager>(),
      Mock.Of<ISystemEnvironment>(),
      fileSystem,
      pathProvider,
      appOptions.Object,
      optionsAccessor);
  }

  private static TestAgentInstaller CreateInstaller(
    IFileSystem fileSystem,
    IProcessManager processManager,
    IFileSystemPathProvider pathProvider)
  {
    return new TestAgentInstaller(
      processManager,
      Mock.Of<ISystemEnvironment>(),
      fileSystem,
      pathProvider);
  }

  private static IFileSystemPathProvider CreatePathProvider()
  {
    var pathProvider = new Mock<IFileSystemPathProvider>();

    pathProvider.Setup(x => x.GetAgentAppSettingsPath()).Returns(ThisInstallSettingsPath);
    pathProvider.Setup(x => x.GetEffectiveInstanceId()).Returns(AppConstants.DefaultInstanceId);
    pathProvider
      .Setup(x => x.GetSettingsDirectoryFor(null, BrandingConstants.BrandName, AppConstants.DefaultInstanceId))
      .Returns(LegacySettingsDirectory);

    return pathProvider.Object;
  }

  private static Mock<IProcess> CreateProcess(int processId, string filePath)
  {
    var process = new Mock<IProcess>();
    process.SetupGet(x => x.Id).Returns(processId);
    process.SetupGet(x => x.FilePath).Returns(filePath);
    return process;
  }

  private static string StagedSettings(Guid deviceId, string? privateKey)
  {
    var keyJson = privateKey is null ? "null" : $"\"{privateKey}\"";

    return $$"""
      {
        "AppOptions": {
          "DeviceId": "{{deviceId}}",
          "PrivateKey": {{keyJson}}
        }
      }
      """;
  }

  private sealed class TestAgentInstaller(
    IProcessManager processManager,
    ISystemEnvironment systemEnvironment,
    IFileSystem? fileSystem = null,
    IFileSystemPathProvider? pathProvider = null,
    IOptionsMonitor<AgentAppOptions>? appOptions = null,
    IOptionsAccessor? optionsAccessor = null)
    : AgentInstallerBase(
      fileSystem ?? Mock.Of<IFileSystem>(),
      pathProvider ?? Mock.Of<IFileSystemPathProvider>(),
      Mock.Of<IControlrApi>(),
      Mock.Of<IDeviceInfoProvider>(),
      optionsAccessor ?? Mock.Of<IOptionsAccessor>(),
      processManager,
      systemEnvironment,
      appOptions ?? Mock.Of<IOptionsMonitor<AgentAppOptions>>(),
      NullLogger<AgentInstallerBase>.Instance,
      Mock.Of<IEd25519KeyProvider>())
  {
    public static string GetInstallDirectoryForTest(string rootDirectory, string? instanceId)
    {
      return GetInstanceInstallDirectory(rootDirectory, instanceId);
    }

    public Result StopProcessesForTest(string targetAgentPath, string targetDesktopClientPath)
    {
      return StopProcesses(targetAgentPath, targetDesktopClientPath);
    }

    public Task UpdateAppSettingsForTest(Uri? serverUri, Guid? tenantId, Guid? deviceId)
    {
      return UpdateAppSettings(serverUri, tenantId, deviceId);
    }
  }
}