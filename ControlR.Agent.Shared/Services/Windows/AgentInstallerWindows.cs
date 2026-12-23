using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using ControlR.Agent.Shared.Models;
using ControlR.Agent.Shared.Options;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.Shared.Services.Processes;
using Microsoft.Extensions.Hosting;
using ControlR.Libraries.Branding;
using Microsoft.Extensions.Options;
using Microsoft.Win32;
using ControlR.Libraries.Shared.Services.Encryption;

namespace ControlR.Agent.Shared.Services.Windows;

[SupportedOSPlatform("windows")]
internal class AgentInstallerWindows(
  IHostApplicationLifetime lifetime,
  IProcessManager processes,
  ISystemEnvironment systemEnvironment,
  IElevationChecker elevationChecker,
  IRetryer retryer,
  IControlrApi controlrApi,
  IDeviceInfoProvider deviceDataGenerator,
  IFileSystemPathProvider fileSystemPathProvider,
  IRegistryAccessor registryAccessor,
  IAgentServiceRegistration agentServiceRegistration,
  ILegacyPathMigrationWindows legacyPathMigration,
  IOptions<InstanceOptions> instanceOptions,
  IFileSystem fileSystem,
  IOptionsAccessor optionsAccessor,
  IOptionsMonitor<AgentAppOptions> appOptions,
  IEd25519KeyProvider keyProvider,
  ILogger<AgentInstallerWindows> logger)
  : AgentInstallerBase(fileSystem, fileSystemPathProvider, controlrApi, deviceDataGenerator, optionsAccessor, processes, systemEnvironment, appOptions, logger, keyProvider), IAgentInstaller
{
  private const string DesktopClientDirectoryName = "DesktopClient";

  private static readonly TimeSpan _desktopProcessExitTimeout = TimeSpan.FromSeconds(15);
  private static readonly SemaphoreSlim _installLock = new(1, 1);

  private readonly IAgentServiceRegistration _agentServiceRegistration = agentServiceRegistration;
  private readonly IElevationChecker _elevationChecker = elevationChecker;
  private readonly ILegacyPathMigrationWindows _legacyPathMigration = legacyPathMigration;
  private readonly IHostApplicationLifetime _lifetime = lifetime;
  private readonly IProcessManager _processes = processes;
  private readonly IRegistryAccessor _registryAccessor = registryAccessor;
  private readonly ISystemEnvironment _systemEnvironment = systemEnvironment;

  public async Task<AgentInstallResult> Install(AgentInstallRequest request)
  {
    if (!await _installLock.WaitAsync(0))
    {
      Logger.LogWarning("Installer lock already acquired.  Aborting.");
      return AgentInstallResult.Fail(InstallerExitCodes.AlreadyRunning, "The installer is already running.");
    }

    try
    {
      Logger.LogInformation("Install started.");

      if (!_systemEnvironment.IsDebug && !_elevationChecker.IsElevated())
      {
        Logger.LogError("Install command must be run as administrator.");
        return AgentInstallResult.Fail(InstallerExitCodes.NotElevated, "Install command must be run as administrator.");
      }

      var handedOffExitCode = await TryHandOffFromAppDir();
      if (handedOffExitCode is not null)
      {
        // Reached only when the installer is started from inside its own install directory, which the
        // updater never does because it downloads to temp first. The copy owns the work, and this
        // process waits for it and reports its exit code, so a caller sees the real result instead of
        // a success from a process that only launched the copy. The caller still has to treat a
        // handoff differently from a failure, because the copy already did any rollback itself.
        return AgentInstallResult.HandedOff(handedOffExitCode.Value);
      }

      var installDir = GetInstallDirectory();
      var targetAgentPath = FilesystemPathProvider.GetAgentExecutablePath();
      var targetDesktopClientPath = Path.Combine(installDir, "DesktopClient", AppConstants.DesktopClientFileName);

      // An install that is already on this machine is registered to run from wherever it was put, and
      // that is the only record of where it is. The service is stopped and its files replaced by a move,
      // never by a second registration beside the one already there.
      var registration = _agentServiceRegistration.TryGetRegistration(GetServiceName());
      var (relocation, registeredElsewhere) = PlanRelocation(installDir, registration, request.PreviousPublisher);
      if (relocation is null && registeredElsewhere)
      {
        return AgentInstallResult.Fail(
          InstallerExitCodes.RegisteredElsewhere,
          $"The agent service is registered to run from {registration!.Directory}, which is not this install's " +
          "directory and is not a layout this build can name. Nothing on this machine was changed.");
      }

      // Set once this install has taken over the registration read above, which is the only registration
      // there is to put back.
      ServiceRegistration? relocatedFrom = null;

      if (relocation is not null && !await _legacyPathMigration.TryStageSettings(relocation))
      {
        return AgentInstallResult.Fail(InstallerExitCodes.RelocationSettingsFailed, "Could not carry this install's settings to the new path.");
      }

      var stopResult = StopAgentService();
      if (!stopResult.IsSuccess)
      {
        Logger.LogError("Failed to stop existing agent service. Aborting installation.");
        return AgentInstallResult.Fail(InstallerExitCodes.StopExistingServiceFailed, "Failed to stop existing agent service.");
      }
      stopResult = StopProcesses(targetAgentPath, targetDesktopClientPath);
      if (!stopResult.IsSuccess)
      {
        Logger.LogError("Failed to stop existing agent processes. Aborting installation.");
        return AgentInstallResult.Fail(InstallerExitCodes.StopExistingProcessesFailed, "Failed to stop existing agent processes.");
      }

      // The install being replaced runs its desktop client from the directory this move removes, and a
      // client still holding that directory is what makes the cleanup after the move fail.
      if (relocation is not null)
      {
        var legacyDesktopClientPath = Path.Combine(
          relocation.InstallDirectory,
          DesktopClientDirectoryName,
          AppConstants.DesktopClientFileName);
        await StopDesktopClientProcesses(legacyDesktopClientPath);
      }

      try
      {
        await retryer.Retry(
          () =>
          {
            if (FileSystem.DirectoryExists(installDir))
            {
              FileSystem.DeleteDirectory(installDir, true);
            }

            FileSystem.CreateDirectory(installDir);
            Logger.LogInformation("Extracting bundle {BundleZipPath} to {InstallDirectory}.", request.BundleZipPath, installDir);
            return ExtractBundleToInstallDirectory(request.BundleZipPath, installDir);
          },
          5,
          TimeSpan.FromSeconds(3));
      }
      catch (Exception ex)
      {
        Logger.LogError(ex, "Unable to copy app to install directory.  Aborting.");
        return AgentInstallResult.Fail(InstallerExitCodes.ExtractFailed, "Unable to copy app to install directory.");
      }

      await UpdateAppSettings(request.ServerUri, request.TenantId, request.DeviceId);

      var createResult = await CreateDeviceOnServer(request.InstallerKeyId, request.InstallerKeySecret, request.TagIds, request.CustomerId);
      if (!createResult.IsSuccess)
      {
        return createResult;
      }

      await WriteBundleHashFile(request.BundleSha256);

      var subcommand = "run";
      if (instanceOptions.Value.InstanceId is { } instanceId)
      {
        subcommand += $" -i {instanceId}";
      }

      var serviceName = GetServiceName();

      // A relocated install keeps its registration, which is what keeps its failure actions, its
      // dependency-free start type, and its place in Services view intact. Create and delete would leave a
      // service that does not exist for as long as a handle to the deleted one is open.
      if (relocation is not null)
      {
        var repointResult = await _agentServiceRegistration.Repoint(serviceName, targetAgentPath, subcommand);
        if (!repointResult.IsSuccess)
        {
          Logger.LogError("Failed to point the {ServiceName} service at the relocated install.", serviceName);
          return AgentInstallResult.Fail(InstallerExitCodes.RepointServiceFailed, "Failed to repoint the agent service.");
        }

        relocatedFrom = registration;
      }
      else
      {
        var createString = $"sc.exe create \"{serviceName}\" binPath= \"\\\"{targetAgentPath}\\\" {subcommand}\" start= auto";
        var configString = $"sc.exe failure \"{serviceName}\" reset= 5 actions= restart/5000";

        var result = await _processes.GetProcessOutput("cmd.exe", $"/c {createString} & {configString}");

        if (!result.IsSuccess)
        {
          Logger.LogResult(result);
          return AgentInstallResult.Fail(InstallerExitCodes.RegisterServiceFailed, "Failed to register the agent service.");
        }
      }

      var bundleExtractDir = FilesystemPathProvider.GetDotnetExtractDirectory();
      _registryAccessor.SetServiceEnvironmentVariable(serviceName, "DOTNET_BUNDLE_EXTRACT_BASE_DIR", bundleExtractDir);
      _registryAccessor.SetSoftwareSasGeneration(true);

      Logger.LogInformation("Creating uninstall registry key.");
      CreateUninstallKey();

      // Only one agent may hold the device's connection on the server, so the replaced install stops
      // before this one starts. Starting beside an install that could not be stopped would leave both
      // signing as the same device, so fail and let the caller put the replaced install back.
      var stopPreviousBrandResult = await StopPreviousBrandService(
        request.PreviousPublisher,
        request.PreviousBrandName,
        request.PreviousInstanceId);
      if (!stopPreviousBrandResult.IsSuccess)
      {
        return AgentInstallResult.Fail(InstallerExitCodes.StopPreviousBrandFailed, $"Failed to stop the {request.PreviousBrandName} install being replaced.");
      }

      var startResult = await StartService();
      if (!startResult.IsSuccess)
      {
        Logger.LogError("The {BrandName} service did not start.", BrandingConstants.BrandName);

        // This build is on disk and registered, and it will not come up. The install being replaced is
        // still complete, so the registration goes back to it and the caller's recovery starts a build that
        // was already running. Nothing else between the repoint and here can fail without that recovery
        // still working from what this install wrote.
        await RestoreOriginalRegistration(serviceName, relocatedFrom);
        return AgentInstallResult.Fail(InstallerExitCodes.StartServiceFailed, startResult.Exception ?? new InvalidOperationException(startResult.Reason), startResult.Reason);
      }

      if (relocation is not null)
      {
        // Only now, with the relocated service confirmed running. Until this point the old install is
        // complete on disk, which is what lets a failure at any earlier step be recovered by starting it.
        _legacyPathMigration.RemoveRelocatedInstall(relocation);
      }

      Logger.LogInformation("Install completed.");
      return AgentInstallResult.Ok(AgentInstallOutcome.Installed);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, $"Error while installing the {BrandingConstants.BrandName} service.");
      return AgentInstallResult.Fail(InstallerExitCodes.GenericFailure, ex);
    }
    finally
    {
      _installLock.Release();
    }
  }

  public async Task RepairDesktopClient(AgentInstallRequest request)
  {
    if (!await _installLock.WaitAsync(0))
    {
      Logger.LogWarning("Installer lock already acquired.  Aborting desktop repair.");
      return;
    }

    try
    {
      Logger.LogInformation("Desktop repair started.");

      if (!_systemEnvironment.IsDebug && !_elevationChecker.IsElevated())
      {
        Logger.LogError("Desktop repair command must be run as administrator.");
        return;
      }

      if (await TryHandOffFromAppDir() is not null)
      {
        return;
      }

      var installDir = GetInstallDirectory();
      var desktopClientPath = Path.Combine(installDir, DesktopClientDirectoryName, AppConstants.DesktopClientFileName);
      var stopResult = await StopDesktopClientProcesses(desktopClientPath);
      if (!stopResult.IsSuccess)
      {
        Logger.LogError("Failed to stop desktop client processes. Aborting desktop repair.");
        return;
      }

      var stageDirectory = await PrepareRepairStage(request.BundleZipPath, installDir);
      ReplaceDesktopClientDirectory(stageDirectory, installDir);
      await WriteBundleHashFile(request.BundleSha256);

      Logger.LogInformation("Desktop repair completed.");
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while repairing the desktop client.");
    }
    finally
    {
      _installLock.Release();
    }
  }

  public async Task Uninstall()
  {
    if (!await _installLock.WaitAsync(0))
    {
      Logger.LogWarning("Installer lock already acquired.  Aborting.");
      return;
    }

    try
    {
      Logger.LogInformation("Uninstall started.");

      if (!_elevationChecker.IsElevated())
      {
        Logger.LogError("Uninstall command must be run as administrator.");
        return;
      }

      if (await TryHandOffFromAppDir() is not null)
      {
        return;
      }

      var installDir = GetInstallDirectory();
      var targetAgentPath = FilesystemPathProvider.GetAgentExecutablePath();
      var targetDesktopClientPath = Path.Combine(installDir, "DesktopClient", AppConstants.DesktopClientFileName);

      var stopResult = StopProcesses(targetAgentPath, targetDesktopClientPath);
      if (!stopResult.IsSuccess)
      {
        return;
      }

      var deleteResult = await _processes.GetProcessOutput("cmd.exe", $"/c sc.exe delete \"{GetServiceName()}\"");
      if (!deleteResult.IsSuccess)
      {
        Logger.LogError("{msg}", deleteResult.Reason);
        return;
      }

      for (var i = 0; i <= 5; i++)
      {
        try
        {
          if (i == 5)
          {
            Logger.LogWarning("Unable to delete installation directory.  Continuing.");
            break;
          }

          FileSystem.DeleteDirectory(GetInstallDirectory(), true);
          break;
        }
        catch (Exception ex)
        {
          Logger.LogWarning(ex, "Failed to delete install directory.  Retrying in a moment.");
          await Task.Delay(3_000);
        }
      }

      // SoftwareSASGeneration is a single machine-wide value, not one per install. Clearing it on
      // uninstall switches off Ctrl + Alt + Del simulation for every other agent still on the
      // machine, silently, since the failure is swallowed at the point SAS is generated. Leave it.
      GetRegistryBaseKey().DeleteSubKeyTree(GetUninstallKeyPath(), false);

      Logger.LogInformation("Uninstall completed.");
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, $"Error while uninstalling the {BrandingConstants.BrandName} service.");
    }
    finally
    {
      _installLock.Release();
    }
  }

  private static RegistryKey GetRegistryBaseKey()
  {
    return RegistryKey.OpenBaseKey(
      RegistryHive.LocalMachine,
      Environment.Is64BitOperatingSystem
        ? RegistryView.Registry64
        : RegistryView.Registry32);
  }

  private static bool IsSameDirectory(string first, string second)
  {
    return string.Equals(first.TrimEnd('\\'), second.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
  }

  private void CreateUninstallKey()
  {
    var installDir = GetInstallDirectory();

    var displayName = $"{BrandingConstants.BrandName} Agent";
    var exePath = FilesystemPathProvider.GetAgentExecutablePath();
    var fileName = Path.GetFileName(exePath);
    var version = FileVersionInfo.GetVersionInfo(exePath);
    var uninstallCommand = Path.Combine(installDir, $"{fileName} uninstall");

    if (instanceOptions.Value.InstanceId is { } instanceId)
    {
      displayName += $" ({instanceId})";
      uninstallCommand += $" -i {instanceId}";
    }

    using var baseKey = GetRegistryBaseKey();

    using var controlrKey = baseKey.CreateSubKey(GetUninstallKeyPath(), true);
    controlrKey.SetValue("DisplayIcon", Path.Combine(installDir, fileName));
    controlrKey.SetValue("DisplayName", displayName);
    controlrKey.SetValue("DisplayVersion", version.FileVersion ?? "0.0.0");
    controlrKey.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    controlrKey.SetValue("Publisher", BrandingConstants.Publisher);
    controlrKey.SetValue("VersionMajor", $"{version.FileMajorPart}", RegistryValueKind.DWord);
    controlrKey.SetValue("VersionMinor", $"{version.FileMinorPart}", RegistryValueKind.DWord);
    controlrKey.SetValue("UninstallString", uninstallCommand);
    controlrKey.SetValue("QuietUninstallString", uninstallCommand);
  }

  private string GetInstallDirectory()
  {
    return FilesystemPathProvider.GetAgentInstallDirectory();
  }

  private string GetServiceName()
  {
    if (string.IsNullOrWhiteSpace(instanceOptions.Value.InstanceId))
    {
      return BrandingConstants.WindowsServiceBaseName;
    }

    return $"{BrandingConstants.WindowsServiceBaseName} ({instanceOptions.Value.InstanceId})";
  }

  private string GetUninstallKeyPath()
  {
    return FilesystemPathProvider.GetUninstallKeyPath();
  }

  /// <summary>
  /// Decides whether the service already on this machine has to be moved onto the directory this build
  /// computes, and whether this build is able to do that.
  /// </summary>
  /// <param name="installDirectory">The directory this build installs into.</param>
  /// <param name="registration">
  /// Where the service this install replaces is registered to run from, read before anything was changed.
  /// </param>
  /// <param name="previousPublisher">
  /// The vendor the resident install reported for itself, which is the directory its paths sit under. Null
  /// is an install from before the publisher became a directory.
  /// </param>
  /// <returns>
  /// The install to move, when the service is registered elsewhere and that place is the directory the
  /// reported identity was written into; nothing to move, when no service is registered or the one
  /// registered is already here; and a flag that the service is registered elsewhere without being
  /// movable, which the caller has to refuse rather than register a second service over it.
  /// </returns>
  private (WindowsPathRelocation? Relocation, bool RegisteredElsewhere) PlanRelocation(
    string installDirectory,
    ServiceRegistration? registration,
    string? previousPublisher)
  {
    if (_systemEnvironment.IsDebug)
    {
      return (null, false);
    }

    if (registration is null || IsSameDirectory(registration.Directory, installDirectory))
    {
      return (null, false);
    }

    return (_legacyPathMigration.Plan(previousPublisher, registration.Directory), true);
  }

  private async Task<string> PrepareRepairStage(string bundleZipPath, string installDir)
  {
    var parentDirectory = Path.GetDirectoryName(installDir)
      ?? throw new DirectoryNotFoundException("Unable to determine the install directory parent.");
    var stageDirectory = Path.Combine(parentDirectory, $"{BrandingConstants.RepairStageDirectoryPrefix}{Guid.NewGuid():N}");

    try
    {
      await retryer.Retry(
        () =>
        {
          if (FileSystem.DirectoryExists(stageDirectory))
          {
            FileSystem.DeleteDirectory(stageDirectory, true);
          }

          FileSystem.CreateDirectory(stageDirectory);
          Logger.LogInformation("Extracting repair bundle {BundleZipPath} to {InstallDirectory}.", bundleZipPath, stageDirectory);
          return ExtractBundleToInstallDirectory(bundleZipPath, stageDirectory);
        },
        5,
        TimeSpan.FromSeconds(3));

      var stagedDesktopClientPath = Path.Combine(stageDirectory, DesktopClientDirectoryName, AppConstants.DesktopClientFileName);
      if (!FileSystem.FileExists(stagedDesktopClientPath))
      {
        throw new FileNotFoundException("The repair bundle does not contain the desktop client executable.", stagedDesktopClientPath);
      }

      return stageDirectory;
    }
    catch
    {
      TryDeleteDirectory(stageDirectory);
      throw;
    }
  }

  private void ReplaceDesktopClientDirectory(string stageDirectory, string installDir)
  {
    var destinationDirectory = Path.Combine(installDir, DesktopClientDirectoryName);
    var stagedDirectory = Path.Combine(stageDirectory, DesktopClientDirectoryName);
    var backupDirectory = $"{destinationDirectory}.backup-{Guid.NewGuid():N}";

    try
    {
      FileSystem.CreateDirectory(installDir);

      if (FileSystem.DirectoryExists(destinationDirectory))
      {
        FileSystem.MoveDirectory(destinationDirectory, backupDirectory);
      }

      FileSystem.MoveDirectory(stagedDirectory, destinationDirectory);

      TryDeleteDirectory(backupDirectory);
    }
    catch
    {
      if (!FileSystem.DirectoryExists(destinationDirectory) && FileSystem.DirectoryExists(backupDirectory))
      {
        FileSystem.MoveDirectory(backupDirectory, destinationDirectory);
      }

      throw;
    }
    finally
    {
      TryDeleteDirectory(stageDirectory);
    }
  }

  /// <summary>
  /// TODO: Temporary migration code for v0.31.x
  /// </summary>
  /// <remarks>
  /// Puts the registration back on the install it was taken off, so the recovery that the caller runs after
  /// a failed install starts a build that was already running rather than this one, which just failed to.
  /// An install that was not moved has nothing here to undo.
  /// </remarks>
  private async Task RestoreOriginalRegistration(string serviceName, ServiceRegistration? registration)
  {
    if (registration is null)
    {
      return;
    }

    var result = await _agentServiceRegistration.Repoint(
      serviceName,
      registration.ExecutablePath,
      registration.RunArguments);

    if (!result.IsSuccess)
    {
      Logger.LogError(
        "The install being replaced is still complete on disk, but {ServiceName} is still registered to run " +
        "from {ExecutablePath}. Reason: {Reason}",
        serviceName,
        registration.ExecutablePath,
        result.Reason);
    }
  }

  private Task<Result> StartService()
  {
    Logger.LogInformation("Starting service.");

    // "sc.exe start" returns as soon as the start is requested, so its result says nothing about
    // whether the service came up. Waiting for the controller to report Running is the real signal,
    // and the caller uses it to decide whether the install being replaced may be removed. Starting
    // through the controller only when the service is stopped avoids a second start request against a
    // service that is already starting, which the controller rejects.
    try
    {
      var serviceName = GetServiceName();
      using var serviceController = new ServiceController(serviceName);

      if (serviceController.Status == ServiceControllerStatus.Stopped)
      {
        serviceController.Start();
      }

      serviceController.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
      return Task.FromResult(Result.Ok());
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "The {ServiceName} service did not reach the running state.", GetServiceName());
      return Task.FromResult(Result.Fail(ex));
    }
  }

  private Result StopAgentService()
  {
    try
    {
      using var existingService = ServiceController.GetServices().FirstOrDefault(x => x.ServiceName == GetServiceName());
      if (existingService is not null)
      {
        Logger.LogInformation("Existing service found.  CanStop value: {value}", existingService.CanStop);
      }
      else
      {
        Logger.LogInformation("No existing service found.");
      }

      if (existingService?.CanStop == true)
      {
        Logger.LogInformation("Stopping service.");
        existingService.Stop();
        existingService.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
      }
      return Result.Ok();
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while stopping agent service.");
      return Result.Fail(ex);
    }
  }

  private async Task<Result> StopDesktopClientProcesses(string targetDesktopClientPath)
  {
    var failures = new List<Exception>();

    try
    {
      var comparison = StringComparison.OrdinalIgnoreCase;
      var procs = ProcessManager
        .GetProcessesByName(BrandingConstants.DesktopClientBaseName)
        .Where(x => string.Equals(x.FilePath, targetDesktopClientPath, comparison));

      foreach (var proc in procs)
      {
        try
        {
          proc.Kill();
          await WaitForProcessExit(proc);
        }
        catch (Exception ex)
        {
          failures.Add(ex);
          Logger.LogError(ex, "Failed to kill desktop client process with ID {DesktopClientProcessId}.", proc.Id);
        }
      }

      return failures.Count == 0 ? Result.Ok() : Result.Fail(new AggregateException(failures));
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while stopping desktop client processes.");
      return Result.Fail(ex);
    }
  }

  private void TryDeleteDirectory(string directoryPath)
  {
    try
    {
      if (FileSystem.DirectoryExists(directoryPath))
      {
        FileSystem.DeleteDirectory(directoryPath, true);
      }
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to delete directory {DirectoryPath}.", directoryPath);
    }
  }

  // Copies this exe to a temp directory and runs the command from there, returning the copy's exit
  // code. The install, repair, and uninstall paths all delete or replace the install directory, so
  // they cannot run while the running exe is inside it. Returns null when this process is not
  // running from the install directory.
  private async Task<int?> TryHandOffFromAppDir()
  {
    var exePath = _systemEnvironment.StartupExePath;
    var appDir = _systemEnvironment.StartupDirectory;

    if (!string.Equals(appDir.TrimEnd('\\'), GetInstallDirectory().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
    {
      return null;
    }

    var args = Environment.GetCommandLineArgs().Skip(1).StringJoin(" ");

    Logger.LogInformation(
      "Installer is being run from the app directory.  " +
      "Copying to temp directory and relaunching with args: {args}.",
      args);

    var dest = Path.Combine(Path.GetTempPath(), $"{BrandingConstants.BrandName}_{Guid.NewGuid()}.exe");

    FileSystem.CopyFile(exePath, dest, true);

    var psi = new ProcessStartInfo
    {
      FileName = dest,
      Arguments = args,
      UseShellExecute = true
    };

    using var handedOff = _processes.Start(psi);
    if (handedOff is null)
    {
      Logger.LogError("Failed to start the temp copy of the installer.");
      return InstallerExitCodes.GenericFailure;
    }

    await handedOff.WaitForExitAsync(CancellationToken.None);
    return handedOff.ExitCode;
  }

  private async Task WaitForProcessExit(IProcess process)
  {
    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.ApplicationStopping);
    timeoutCts.CancelAfter(_desktopProcessExitTimeout);

    try
    {
      await process.WaitForExitAsync(timeoutCts.Token);
    }
    catch (OperationCanceledException) when (_lifetime.ApplicationStopping.IsCancellationRequested)
    {
      throw;
    }
    catch (OperationCanceledException ex)
    {
      throw new System.TimeoutException(
        $"Desktop client process {process.Id} did not exit within {_desktopProcessExitTimeout}.",
        ex);
    }
  }
}
