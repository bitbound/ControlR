using System.Runtime.Versioning;
using ControlR.Agent.Shared.Options;
using ControlR.Libraries.Branding;
using ControlR.Libraries.Shared.Services.FileSystem;
using Microsoft.Extensions.Options;

namespace ControlR.Agent.Shared.Services.Windows;

/// <summary>
/// TODO: Temporary migration code for v0.31.x
/// </summary>
/// <remarks>
/// <para>
/// One-time migration code. It names the directory an existing install was written into so that install can
/// be found, moved, and then removed, none of which the installer could do by formula alone: the install
/// already on the machine was written by a build whose compiled branding put it somewhere else. Once no
/// device reports an agent version below the first release carrying this, delete this file, its
/// registration, and its call sites in <see cref="AgentInstallerWindows"/>, and the permanent guard there
/// takes over every case.
/// </para>
/// <para>
/// It runs inside the installer rather than the agent because the agent that is installed is the one
/// with the old formula compiled in. It cannot be told about a path it has no name for, but it already
/// launches this installer on any bundle hash mismatch, which is the handover this relies on.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public interface ILegacyPathMigrationWindows
{
  /// <summary>
  /// Resolves the relocation for a service that is registered to run outside the directory this build
  /// computes for itself.
  /// </summary>
  /// <param name="previousPublisher">
  /// The vendor the resident install reported when it started this migration, which is the directory its
  /// paths sit under. Null is the install from before the publisher became a directory at all.
  /// </param>
  /// <param name="registeredDirectory">
  /// The directory the service is registered to run from, which is the only machine state that records
  /// where the existing install's files are.
  /// </param>
  /// <returns>
  /// The install to move, or null when the registered directory is not a layout this class can name. A
  /// caller must not move a layout it cannot also find again, and must not remove a directory it did not
  /// write.
  /// </returns>
  WindowsPathRelocation? Plan(string? previousPublisher, string registeredDirectory);

  /// <summary>
  /// Removes the relocated install's executable directory and the two settings files this move carried
  /// over, once the relocated service is running. The rest of the old settings tree stays.
  /// </summary>
  void RemoveRelocatedInstall(WindowsPathRelocation relocation);

  /// <summary>
  /// Copies the settings that carry this device's identity into the directory the relocated install reads
  /// its own settings from. Nothing under the old directories is touched here, which is what leaves the
  /// old install bootable if the move fails after this point.
  /// </summary>
  Task<bool> TryStageSettings(WindowsPathRelocation relocation);
}

[SupportedOSPlatform("windows")]
internal sealed class LegacyPathMigrationWindows(
  TimeProvider timeProvider,
  IFileSystem fileSystem,
  IFileSystemPathProvider pathProvider,
  IOptionsAccessor optionsAccessor,
  IOptionsMonitor<AgentAppOptions> appOptions,
  ILogger<LegacyPathMigrationWindows> logger) : ILegacyPathMigrationWindows
{
  private const string AppSettingsFileName = "appsettings.json";

  private static readonly TimeSpan _settingsChangeTimeout = TimeSpan.FromSeconds(30);

  private readonly IOptionsMonitor<AgentAppOptions> _appOptions = appOptions;
  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly ILogger<LegacyPathMigrationWindows> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly IFileSystemPathProvider _pathProvider = pathProvider;

  public WindowsPathRelocation? Plan(string? previousPublisher, string registeredDirectory)
  {
    using var _ = _logger.BeginMemberScope();

    var instanceSegment = GetLastSegment(registeredDirectory);
    var instanceId = string.Equals(instanceSegment, AppConstants.DefaultInstanceId, StringComparison.OrdinalIgnoreCase)
      ? null
      : instanceSegment;

    // The brand and instance come from the registration itself, and the vendor from what the resident
    // install reported, so this names the directory that install was written into by formula rather than
    // by guessing at whatever precedes the brand segment. A layout no identity produces is not moved.
    var previousDirectory = previousPublisher is null
      ? GetVendorlessInstallDirectory(registeredDirectory, instanceId)
      : _pathProvider.GetAgentInstallDirectoryFor(
          publisherName: previousPublisher,
          brandName: BrandingConstants.BrandName,
          instanceId: instanceId);

    if (previousDirectory is null || !SameDirectory(previousDirectory, registeredDirectory))
    {
      _logger.LogInformation(
        "The service is registered at {RegisteredDirectory}, which is not the path brand {BrandName} would " +
        "have been written at under publisher {PreviousPublisher}, so it is left where it is.",
        registeredDirectory,
        BrandingConstants.BrandName,
        previousPublisher ?? "the absence of one");
      return null;
    }

    return new WindowsPathRelocation(
      registeredDirectory,
      _pathProvider.GetSettingsDirectoryFor(
        publisherName: previousPublisher,
        brandName: BrandingConstants.BrandName,
        instanceId: instanceId));
  }

  public void RemoveRelocatedInstall(WindowsPathRelocation relocation)
  {
    using var _ = _logger.BeginMemberScope();

    // Best effort. The relocated install is running, and a directory left behind is recoverable in a way
    // that reporting a successful move as a failure is not.
    TryDeleteDirectory(relocation.InstallDirectory);

    // Only the files this move carried over are removed from the settings tree. That tree also holds this
    // brand's log history and the desktop client's per-user state, which are the replaced install's, not
    // this move's to discard, and the old desktop client can still be writing to it.
    TryDeleteFile(GetFile(relocation.SettingsDirectory, AppSettingsFileName));
    TryDeleteFile(GetFile(relocation.SettingsDirectory, BrandingConstants.BundleHashFileName));
  }

  public async Task<bool> TryStageSettings(WindowsPathRelocation relocation)
  {
    using var _ = _logger.BeginMemberScope();

    var sourceSettingsPath = GetFile(relocation.SettingsDirectory, AppSettingsFileName);
    if (!_fileSystem.FileExists(sourceSettingsPath))
    {
      _logger.LogError(
        "Cannot relocate: no settings file at {SourceSettingsPath}, so this device's signing key could not " +
        "carry over. Nothing on this machine was changed.",
        sourceSettingsPath);
      return false;
    }

    var destinationDirectory = _pathProvider.GetSettingsDirectoryFor(
      publisherName: BrandingConstants.Publisher,
      brandName: BrandingConstants.BrandName,
      instanceId: _pathProvider.GetEffectiveInstanceId());

    try
    {
      _fileSystem.CreateDirectory(destinationDirectory);

      var tcs = new TaskCompletionSource();
      using var changeRegistration = _appOptions.OnChange(_ => tcs.TrySetResult());

      var destinationSettingsPath = GetFile(destinationDirectory, AppSettingsFileName);
      _fileSystem.CopyFile(sourceSettingsPath, destinationSettingsPath, overwrite: true);

      // The file holds the device signing key in plaintext, so it gets the same restrictions the running
      // install puts on its own copy rather than whatever the copy inherited.
      _optionsAccessor.RestrictAccess(destinationSettingsPath);

      var hashFileName = BrandingConstants.BundleHashFileName;
      var sourceHashPath = GetFile(relocation.SettingsDirectory, hashFileName);
      if (_fileSystem.FileExists(sourceHashPath))
      {
        _fileSystem.CopyFile(sourceHashPath, GetFile(destinationDirectory, hashFileName), overwrite: true);
      }

      using var cts = new CancellationTokenSource(_settingsChangeTimeout, timeProvider);
      await tcs.Task.WaitAsync(cts.Token);

      _logger.LogInformation(
        "Staged this install's settings from {SourceSettingsPath} into {DestinationDirectory} for the relocated install to read.",
        sourceSettingsPath,
        destinationDirectory);
      return true;
    }
    catch (OperationCanceledException)
    {
      // The copy is on disk and correct, so a monitor that has not reloaded costs nothing here.
      _logger.LogWarning(
        "Staged the settings into {DestinationDirectory}, but the configuration monitor did not reload within {TimeoutSeconds} seconds.",
        destinationDirectory,
        _settingsChangeTimeout.TotalSeconds);
      return true;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex,
        "Cannot relocate: the settings file could not be written into {DestinationDirectory}, so the relocated " +
        "install would register a new device. Nothing under {InstallDirectory} was changed.",
        destinationDirectory,
        relocation.InstallDirectory);
      return false;
    }
  }

  private static string GetLastSegment(string directoryPath)
  {
    var trimmed = TrimEnd(directoryPath);
    var lastSeparator = trimmed.LastIndexOf('\\');
    return lastSeparator < 0 ? trimmed : trimmed[(lastSeparator + 1)..];
  }

  private static string? GetVendorlessInstallDirectory(string registeredDirectory, string? instanceId)
  {
    // The released layout wrote the install under a drive's literal Program Files folder. The current
    // formula resolves the known folder, which answers Program Files (x86) to a 32-bit process on 64-bit
    // Windows and a relocated drive elsewhere, so the shape is read from the registration instead. The
    // path is joined by hand because it names a Windows path even on a build host where Path does not
    // treat a backslash as a separator.
    if (registeredDirectory.Length < 3 ||
        !char.IsLetter(registeredDirectory[0]) ||
        registeredDirectory[1] is not ':' ||
        registeredDirectory[2] is not '\\')
    {
      return null;
    }

    var brandDirectory = InstallPathNames.Directories(publisherName: null, BrandingConstants.BrandName)[0];
    var resolvedInstanceId = string.IsNullOrWhiteSpace(instanceId)
      ? AppConstants.DefaultInstanceId
      : instanceId;

    return $"{registeredDirectory[..3]}Program Files\\{brandDirectory}\\{resolvedInstanceId}";
  }

  private static bool SameDirectory(string first, string second)
  {
    return string.Equals(TrimEnd(first), TrimEnd(second), StringComparison.OrdinalIgnoreCase);
  }

  private static string TrimEnd(string directoryPath)
  {
    return directoryPath.TrimEnd('\\');
  }

  private string GetFile(string directoryPath, string fileName)
  {
    return _fileSystem.JoinPaths('\\', directoryPath, fileName);
  }

  private void TryDeleteDirectory(string directoryPath)
  {
    try
    {
      if (_fileSystem.DirectoryExists(directoryPath))
      {
        _fileSystem.DeleteDirectory(directoryPath, true);
        _logger.LogInformation("Removed {DirectoryPath}, which the relocated install no longer uses.", directoryPath);
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to remove {DirectoryPath}. It can be deleted by hand.", directoryPath);
    }
  }

  private void TryDeleteFile(string filePath)
  {
    try
    {
      if (_fileSystem.FileExists(filePath))
      {
        _fileSystem.DeleteFile(filePath);
        _logger.LogInformation("Removed {FilePath}, which the relocated install now has its own copy of.", filePath);
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to remove {FilePath}. It can be deleted by hand.", filePath);
    }
  }
}
