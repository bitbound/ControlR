using System.Diagnostics;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Branding;
using ControlR.Libraries.Shared.Services;

namespace ControlR.Libraries.Shared.Constants;

public static class AppConstants
{
  public const string AgentHubPath = "/hubs/agent";
  public const string AssistHubPath = "/hubs/assist";
  public const int DefaultHubDtoChunkSize = 100;
  public const string DefaultInstanceId = "default";
  public const double DefaultRemoteControlAutoQualityLowerThresholdMbps = 5d;
  public const int DefaultRemoteControlAutoQualityMaximum = 80;
  public const int DefaultRemoteControlAutoQualityMinimum = 20;
  public const double DefaultRemoteControlAutoQualityUpperThresholdMbps = 15d;
  public const bool DefaultRemoteControlCaptureCursor = false;
  public const ImageFormat DefaultRemoteControlEncodingFormat = ImageFormat.Jpeg;
  public const bool DefaultRemoteControlIsAutoQualityEnabled = false;
  public const bool DefaultRemoteControlIsMaxBandwidthEnabled = false;
  public const int DefaultRemoteControlManualQuality = 75;
  public const double DefaultRemoteControlMaxBandwidthMbps = 15d;
  public const int DefaultVncPort = 5900;

  /// <summary>
  /// Bytes left in a hub message for the invocation envelope around a payload that is capped at
  /// <see cref="MaxHubReceiveMessageSize" />.
  /// </summary>
  public const int HubMessageEnvelopeReserveBytes = 4_096;

  /// <summary>
  /// The largest hub message either end will accept. Both the server's SignalR configuration and any
  /// payload that has to fit in a single hub message derive from this, so they cannot drift apart.
  /// </summary>
  public const int MaxHubReceiveMessageSize = 100_000;

  /// <summary>
  /// A background result is one Postgres row per device per run, so the stored row and not the server's
  /// 100 MB intake cap binds this.
  /// </summary>
  public const int PwshMaxBackgroundOutputBytesPerStream = 1024 * 1024;

  /// <summary>
  /// The most bytes one output stream may contribute to a single hub response, so the response and its
  /// envelope stay under <see cref="MaxHubReceiveMessageSize" />.
  /// </summary>
  public const int PwshMaxOutputBytesPerStream =
    (MaxHubReceiveMessageSize - HubMessageEnvelopeReserveBytes) / 2;

  public const string ViewerHubPath = "/hubs/viewer";
  public const string WebSocketRelayPath = "/relay";

  public static string DesktopClientFileName =>
    SystemEnvironment.Instance.Platform switch
    {
      SystemPlatform.Windows => $"{BrandingConstants.DesktopClientBaseName}.exe",
      SystemPlatform.Linux or SystemPlatform.MacOs => BrandingConstants.DesktopClientBaseName,
      _ => throw new PlatformNotSupportedException()
    };
  public static string FfmpegFileName =>
    SystemEnvironment.Instance.Platform switch
    {
      SystemPlatform.Windows => "ffmpeg.exe",
      SystemPlatform.Linux or SystemPlatform.MacOs => "ffmpeg",
      _ => throw new PlatformNotSupportedException()
    };
  public static Uri? ServerUri
  {
    get
    {
      if (OperatingSystem.IsWindows() && Debugger.IsAttached)
      {
        return DevServerUri;
      }

      return null;
    }
  }
  public static int SignalrMaxMessageSize => 30 * 1024;

  private static Uri DevServerUri { get; } = new("http://localhost:5120");

  public static string GetAgentFileName(SystemPlatform platform)
  {
    return GetAgentFileName(platform, BrandingConstants.BrandName);
  }

  /// <summary>
  /// Gets the agent executable's file name for a given brand. A build needs this when it has to address
  /// an install of a brand other than its own, whose executable is named for that brand.
  /// </summary>
  public static string GetAgentFileName(SystemPlatform platform, string brandName)
  {
    var agentBaseName = new BrandNames(brandName).AgentBaseName;

    return platform switch
    {
      SystemPlatform.Windows => $"{agentBaseName}.exe",
      SystemPlatform.Android => $"{agentBaseName}.exe",
      SystemPlatform.Linux => agentBaseName,
      SystemPlatform.MacOs => agentBaseName,
      _ => throw new PlatformNotSupportedException()
    };
  }

  /// <summary>
  /// Gets the download path for the Flash Assist app for a specific runtime. The app is portable, so
  /// each runtime gets one file: an executable on Windows, a bare binary on Linux, a disk image on
  /// macOS.
  /// </summary>
  public static string GetAssistDownloadPath(RuntimeId runtime)
  {
    var assistBase = BrandingConstants.AssistBaseName;
    return runtime switch
    {
      RuntimeId.WinX64 => $"/downloads/win-x64/{assistBase}.exe",
      RuntimeId.WinX86 => $"/downloads/win-x86/{assistBase}.exe",
      RuntimeId.LinuxX64 => $"/downloads/linux-x64/{assistBase}",
      RuntimeId.MacOsX64 => $"/downloads/osx-x64/{assistBase}.dmg",
      RuntimeId.MacOsArm64 => $"/downloads/osx-arm64/{assistBase}.dmg",
      _ => throw new PlatformNotSupportedException()
    };
  }

  /// <summary>
  /// Gets the download path for the bundle ZIP containing both Agent and DesktopClient for a specific runtime.
  /// </summary>
  public static string GetBundleZipDownloadPath(RuntimeId runtime)
  {
    return runtime switch
    {
      RuntimeId.WinX64 => $"/downloads/win-x64/{BrandingConstants.BundleZipBaseName}.zip",
      RuntimeId.WinX86 => $"/downloads/win-x86/{BrandingConstants.BundleZipBaseName}.zip",
      RuntimeId.LinuxX64 => $"/downloads/linux-x64/{BrandingConstants.BundleZipBaseName}.zip",
      RuntimeId.MacOsX64 => $"/downloads/osx-x64/{BrandingConstants.BundleZipBaseName}.zip",
      RuntimeId.MacOsArm64 => $"/downloads/osx-arm64/{BrandingConstants.BundleZipBaseName}.zip",
      _ => throw new PlatformNotSupportedException()
    };
  }

  /// <summary>
  /// Gets the download path for the bootstrap installer for a specific runtime.
  /// </summary>
  public static string GetInstallerDownloadPath(RuntimeId runtime)
  {
    var installerBase = BrandingConstants.InstallerBaseName;
    return runtime switch
    {
      RuntimeId.WinX64 => $"/downloads/win-x64/{installerBase}.exe",
      RuntimeId.WinX86 => $"/downloads/win-x86/{installerBase}.exe",
      RuntimeId.LinuxX64 => $"/downloads/linux-x64/{installerBase}",
      RuntimeId.MacOsX64 => $"/downloads/osx-x64/{installerBase}",
      RuntimeId.MacOsArm64 => $"/downloads/osx-arm64/{installerBase}",
      _ => throw new PlatformNotSupportedException()
    };
  }

  public static string GetInstallerFileName(SystemPlatform platform)
  {
    var installerBase = BrandingConstants.InstallerBaseName;
    return platform switch
    {
      SystemPlatform.Windows => $"{installerBase}.exe",
      SystemPlatform.Android => $"{installerBase}.exe",
      SystemPlatform.Linux => installerBase,
      SystemPlatform.MacOs => installerBase,
      _ => throw new PlatformNotSupportedException()
    };
  }
}
