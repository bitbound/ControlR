namespace ControlR.Agent.Shared.Models;

/// <summary>
/// Exit codes returned by the agent installer process. These are a process contract between the
/// installer and whatever launched it, such as a shell or a deploy script. They are not part of the
/// REST API and never cross a network boundary, so they live with the installer code rather than in
/// the API contracts.
/// </summary>
public static class InstallerExitCodes
{
  public const int AlreadyRunning = 20;
  public const int BrandMismatch = 11;
  public const int BundleHashMismatch = 14;
  public const int BundleMetadataFailed = 10;
  public const int DeviceCreationFailed = 36;
  public const int DownloadFailed = 13;
  public const int ExtractFailed = 26;

  /// <summary>An unclassified failure, including an unexpected exception. System.CommandLine also
  /// returns 1 for a parse error, so a caller that needs to tell those apart reads the output.</summary>
  public const int GenericFailure = 1;
  public const int InstallerKeyExhausted = 35;
  public const int InstallerKeyExpired = 34;
  public const int InstallerKeyInvalidSecret = 32;
  public const int InstallerKeyNotFound = 31;
  public const int InstallerKeyRevoked = 33;
  public const int InstallerKeySecretMissing = 30;
  public const int MigrationSettingsMissing = 12;
  public const int NotElevated = 21;
  public const int RegisteredElsewhere = 22;
  public const int RegisterServiceFailed = 40;
  public const int RelocationSettingsFailed = 23;
  public const int RepointServiceFailed = 41;
  public const int StartServiceFailed = 42;
  public const int StopExistingProcessesFailed = 25;
  public const int StopExistingServiceFailed = 24;
  public const int StopPreviousBrandDesktopFailed = 44;
  public const int StopPreviousBrandFailed = 43;
  public const int Success = 0;
}
