using System.Runtime.Versioning;
using ControlR.Agent.Common.Interfaces;
using ControlR.Agent.Common.Services;
using ControlR.Agent.Common.Services.Ipc;
using ControlR.Agent.Common.Services.Windows;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.NativeInterop.Windows;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Primitives;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.Shared.Services.Processes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ControlR.Agent.Common.Tests;

[SupportedOSPlatform("windows8.0")]
public class DesktopClientWatcherWinTests
{
  private readonly Mock<IDesktopClientFileVerifier> _desktopClientFileVerifier = new();
  private readonly Mock<IDesktopSessionProvider> _desktopSessionProvider = new();
  private readonly Mock<ISystemEnvironment> _environment = new();
  private readonly Mock<IFileSystem> _fileSystem = new();
  private readonly Mock<IIpcServerStore> _ipcServerStore = new();
  private readonly ILogger<DesktopClientLaunchTracker> _launchTrackerLogger = new NullLogger<DesktopClientLaunchTracker>();
  private readonly Mock<ILogger<DesktopClientWatcherWin>> _logger = new();
  private readonly Mock<IFileSystemPathProvider> _pathProvider = new();
  private readonly Mock<IProcessManager> _processManager = new();
  private readonly Mock<IOptionsAccessor> _settingsProvider = new();
  private readonly FakeTimeProvider _timeProvider = new(DateTimeOffset.UtcNow);
  private readonly Mock<IWaiter> _waiter = new();
  private readonly Mock<IWin32Interop> _win32Interop = new();

  [Fact]
  public void Reconcile_WhenGraceWindowExpires_RemovesTrackedLaunch()
  {
    HashSet<int> activeSessionIds = [5];
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var process = CreateProcess(processId: 101, sessionId: 5, hasExited: false);

    tracker.TrackLaunch(5, process.Object);
    _timeProvider.Advance(DesktopClientLaunchTracker.StartupGracePeriod + TimeSpan.FromSeconds(1));

    tracker.Reconcile(activeSessionIds, []);

    Assert.Equal(0, tracker.Count);
    Assert.False(tracker.IsSessionCovered(5, []));
  }

  [Fact]
  public void Reconcile_WhenIpcRegistrationObserved_ClearsTrackedLaunch()
  {
    HashSet<int> activeSessionIds = [5];
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var process = CreateProcess(processId: 101, sessionId: 5, hasExited: false);

    tracker.TrackLaunch(5, process.Object);
    tracker.Reconcile(
      activeSessionIds,
      [new DesktopSession { ProcessId = 202, SystemSessionId = 5 }]);

    Assert.Equal(0, tracker.Count);
  }

  [Fact]
  public void Reconcile_WhenTrackedProcessExits_RemovesTrackedLaunch()
  {
    HashSet<int> activeSessionIds = [5];
    var hasExited = false;
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var process = CreateProcess(processId: 101, sessionId: 5, hasExited: () => hasExited);

    tracker.TrackLaunch(5, process.Object);
    hasExited = true;

    tracker.Reconcile(activeSessionIds, []);

    Assert.Equal(0, tracker.Count);
    Assert.False(tracker.IsSessionCovered(5, []));
  }

  [Fact]
  public void Reconcile_WhenTrackedProcessSessionIdThrows_RemovesTrackedLaunch()
  {
    HashSet<int> activeSessionIds = [5];
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var process = CreateProcessWithThrowingSessionId(processId: 101, hasExited: false);

    tracker.TrackLaunch(5, process.Object);

    tracker.Reconcile(activeSessionIds, []);

    Assert.Equal(0, tracker.Count);
    Assert.False(tracker.IsSessionCovered(5, []));
  }

  [Fact]
  public async Task RunIteration_WhenInstallationVerificationSucceeds_ClearsInstallationFailureState()
  {
    IProcess? startedProcess = null;
    var repairCoordinator = new Mock<IDesktopClientRepairCoordinator>();
    var watcher = CreateWatcher(repairCoordinator: repairCoordinator.Object);

    _desktopSessionProvider
      .Setup(x => x.GetActiveDesktopClients())
      .ReturnsAsync([]);
    _win32Interop
      .Setup(x => x.CreateInteractiveSystemProcess(
        It.IsAny<string>(),
        5,
        true,
        out startedProcess))
      .Returns(false);

    await watcher.RunIteration(
      [new DesktopSession { SystemSessionId = 5 }],
      [],
      CancellationToken.None);

    repairCoordinator.Verify(x => x.ReportHealthy("desktop-installation"), Times.Once);
  }

  [Fact]
  public async Task RunIteration_WhenInstanceIdIsMissing_OmitsInstanceIdArgument()
  {
    using var mutationLock = Mock.Of<IDisposable>();
    var launchedCommand = string.Empty;
    IProcess? startedProcess = CreateProcess(101, 5, hasExited: false).Object;
    var watcher = CreateWatcher(instanceId: string.Empty);

    _desktopSessionProvider
      .Setup(x => x.GetActiveDesktopClients())
      .ReturnsAsync([]);
    _win32Interop
      .Setup(x => x.CreateInteractiveSystemProcess(
        It.Is<string>(value => CaptureLaunchCommand(value, ref launchedCommand)),
        5,
        true,
        out startedProcess))
      .Returns(true);

    await watcher.RunIteration(
      [new DesktopSession { SystemSessionId = 5 }],
      [],
      CancellationToken.None);

    Assert.DoesNotContain("--instance-id", launchedCommand, StringComparison.Ordinal);
    Assert.Equal("\"C:\\ControlR\\DesktopClient\\ControlR.DesktopClient.exe\"", launchedCommand);
  }

  [Fact]
  public async Task RunIteration_WhenLaunchedProcessExitsBeforeRegistration_RemovesTrackedLaunchImmediately()
  {
    IProcess? startedProcess = CreateProcess(101, 5, hasExited: true).Object;
    var repairCoordinator = new Mock<IDesktopClientRepairCoordinator>();
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var watcher = CreateWatcher(repairCoordinator: repairCoordinator.Object, launchTracker: tracker);

    _desktopSessionProvider
      .Setup(x => x.GetActiveDesktopClients())
      .ReturnsAsync([]);
    _win32Interop
      .Setup(x => x.CreateInteractiveSystemProcess(
        It.IsAny<string>(),
        5,
        true,
        out startedProcess))
      .Returns(true);

    await watcher.RunIteration(
      [new DesktopSession { SystemSessionId = 5 }],
      [],
      CancellationToken.None);

    Assert.Equal(0, tracker.Count);
    repairCoordinator.Verify(
      x => x.ReportFailure(
        "windows-session-5",
        "Failed to launch desktop client in session 5.",
        false),
      Times.Once);
  }

  [Fact]
  public void TrackLaunch_MarksSessionCoveredBeforeRegistration()
  {
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var process = CreateProcess(processId: 101, sessionId: 5, hasExited: false);

    tracker.TrackLaunch(5, process.Object);

    Assert.True(tracker.IsSessionCovered(5, []));
  }

  [Fact]
  public void TrackLaunch_WhenReplacingExistingLaunch_StopsExistingProcess()
  {
    var tracker = new DesktopClientLaunchTracker(_timeProvider, _launchTrackerLogger);
    var existingProcess = CreateProcess(processId: 101, sessionId: 5, hasExited: false);
    var replacementProcess = CreateProcess(processId: 102, sessionId: 5, hasExited: false);

    tracker.TrackLaunch(5, existingProcess.Object);
    tracker.TrackLaunch(5, replacementProcess.Object);

    existingProcess.Verify(x => x.Kill(), Times.Once);
    Assert.Equal(1, tracker.Count);
    Assert.True(tracker.IsSessionCovered(5, []));
  }

  private static bool CaptureLaunchCommand(string value, ref string launchedCommand)
  {
    launchedCommand = value;
    return true;
  }

  private static Mock<IProcess> CreateProcess(int processId, int sessionId, bool hasExited)
  {
    return CreateProcess(processId, sessionId, () => hasExited);
  }

  private static Mock<IProcess> CreateProcess(int processId, int sessionId, Func<bool> hasExited)
  {
    var process = new Mock<IProcess>();
    process.SetupGet(x => x.Id).Returns(processId);
    process.SetupGet(x => x.SessionId).Returns(sessionId);
    process.SetupGet(x => x.HasExited).Returns(() => hasExited());
    return process;
  }

  private static Mock<IProcess> CreateProcessWithThrowingSessionId(int processId, bool hasExited)
  {
    var process = new Mock<IProcess>();
    process.SetupGet(x => x.Id).Returns(processId);
    process.SetupGet(x => x.HasExited).Returns(hasExited);
    process.SetupGet(x => x.SessionId).Throws<InvalidOperationException>();
    return process;
  }

  private DesktopClientWatcherWin CreateWatcher(
    string instanceId = "instance-1",
    IDesktopClientRepairCoordinator? repairCoordinator = null,
    IDesktopClientLaunchTracker? launchTracker = null)
  {
    launchTracker ??= new DesktopClientLaunchTracker(
      _timeProvider,
      _launchTrackerLogger);

    _environment.SetupGet(x => x.IsDebug).Returns(false);
    _environment.SetupGet(x => x.StartupDirectory).Returns("C:\\ControlR");
    _settingsProvider.SetupGet(x => x.InstanceId).Returns(instanceId);
    _desktopClientFileVerifier
      .Setup(x => x.VerifyFile(It.IsAny<string>()))
      .Returns(Result.Ok());
    _fileSystem
      .Setup(x => x.FileExists(It.IsAny<string>()))
      .Returns(true);
    _pathProvider.Setup(x => x.GetDesktopExecutablePath()).Returns("C:\\ControlR\\DesktopClient\\ControlR.DesktopClient.exe");
    _waiter
      .Setup(x => x.WaitFor(
        It.IsAny<Func<bool>>(),
        It.IsAny<TimeSpan?>(),
        It.IsAny<Func<Task>?>(),
        It.IsAny<bool>(),
        It.IsAny<CancellationToken>()))
      .ReturnsAsync(false);

    return new DesktopClientWatcherWin(
      _timeProvider,
      _win32Interop.Object,
      _processManager.Object,
      _ipcServerStore.Object,
      repairCoordinator ?? Mock.Of<IDesktopClientRepairCoordinator>(),
      _environment.Object,
      _fileSystem.Object,
      _settingsProvider.Object,
      _desktopSessionProvider.Object,
      _desktopClientFileVerifier.Object,
      launchTracker,
      _waiter.Object,
      _pathProvider.Object,
      _logger.Object);
  }
}
