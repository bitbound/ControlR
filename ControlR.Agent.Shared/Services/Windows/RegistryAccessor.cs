using System.Runtime.Versioning;
using ControlR.Libraries.Shared.Helpers;
using Microsoft.Win32;

namespace ControlR.Agent.Shared.Services.Windows;

/// <summary>
/// Reads and writes Windows registry settings used by the agent service.
/// </summary>
public interface IRegistryAccessor
{
  /// <summary>
  /// Gets the <c>PromptOnSecureDesktop</c> policy value.
  /// </summary>
  /// <returns><c>true</c> if prompting on the secure desktop is enabled; otherwise, <c>false</c>.</returns>
  bool GetPromptOnSecureDesktop();

  /// <summary>
  /// Gets the RDP port number from the registry.
  /// </summary>
  /// <returns>A <see cref="Result{T}"/> containing the port number on success, or a failure message if the value cannot be read.</returns>
  Result<int> GetRdpPort();

  /// <summary>
  /// Gets the executable path a Windows service is registered to run, from its <c>ImagePath</c> value.
  /// This is the only machine state that records where a service's files actually are, which is what a
  /// caller needs when the path formula changed after the service was created.
  /// </summary>
  /// <param name="serviceName">The name of the Windows service.</param>
  /// <returns>The registered path, or null when the service or its value is absent.</returns>
  string? GetServiceImagePath(string serviceName);

  /// <summary>
  /// Whether a service's registry key exists, independent of whether its <c>ImagePath</c> can be read.
  /// A read that fails reports <c>true</c>, so a caller deciding whether to put a service back assumes
  /// the service is there.
  /// </summary>
  /// <param name="serviceName">The name of the Windows service.</param>
  /// <returns><c>true</c> when the service is registered or its key cannot be read; otherwise, <c>false</c>.</returns>
  bool ServiceKeyExists(string serviceName);

  /// <summary>
  /// Sets the <c>PromptOnSecureDesktop</c> policy value.
  /// </summary>
  /// <param name="enabled"><c>true</c> to enable prompting on the secure desktop; <c>false</c> to disable it.</param>
  void SetPromptOnSecureDesktop(bool enabled);

  /// <summary>
  /// Sets an environment variable for a Windows service via its registry <c>Environment</c> multi-string value.
  /// </summary>
  /// <param name="serviceName">The name of the Windows service.</param>
  /// <param name="variableName">The environment variable name.</param>
  /// <param name="value">The environment variable value.</param>
  void SetServiceEnvironmentVariable(string serviceName, string variableName, string value);

  /// <summary>
  /// Enables or disables <c>SoftwareSASGeneration</c> so the app can simulate the Ctrl+Alt+Del secure attention sequence.
  /// </summary>
  /// <param name="isEnabled"><c>true</c> to enable; <c>false</c> to revert to the default.</param>
  void SetSoftwareSasGeneration(bool isEnabled);
}

internal class RegistryAccessor(
  IElevationChecker elevation,
  ILogger<RegistryAccessor> logger) : IRegistryAccessor
{
  [SupportedOSPlatform("windows")]
  public bool GetPromptOnSecureDesktop()
  {
    try
    {
      using var subkey =
        Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", false);
      if (subkey?.GetValue("PromptOnSecureDesktop", 1) is int promptValue)
      {
        return promptValue == 1;
      }
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while getting PromptOnSecureDesktop.");
    }

    return true;
  }

  [SupportedOSPlatform("windows")]
  public Result<int> GetRdpPort()
  {
    try
    {
      using var rdpKey =
        Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Control\\Terminal Server\\WinStations\\RDP-Tcp",
          false);
      Guard.IsNotNull(rdpKey);
      var port = (int)rdpKey.GetValue("PortNumber", 3389);
      return Result.Ok(port);
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while getting RDP port from registry.");
      return Result.Fail<int>("Failed to determine RDP port.");
    }
  }

  [SupportedOSPlatform("windows")]
  public string? GetServiceImagePath(string serviceName)
  {
    try
    {
      using var serviceKey =
        Registry.LocalMachine.OpenSubKey(GetServiceKeyPath(serviceName), false);

      // ImagePath is REG_EXPAND_SZ, so a value written by another installer can still carry the
      // environment markers rather than the resolved path.
      return serviceKey?.GetValue("ImagePath") is string imagePath && !string.IsNullOrWhiteSpace(imagePath)
        ? Environment.ExpandEnvironmentVariables(imagePath)
        : null;
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while getting the ImagePath of service {ServiceName}.", serviceName);
      return null;
    }
  }

  [SupportedOSPlatform("windows")]
  public bool ServiceKeyExists(string serviceName)
  {
    try
    {
      using var serviceKey =
        Registry.LocalMachine.OpenSubKey(GetServiceKeyPath(serviceName), false);

      return serviceKey is not null;
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while reading the service key for {ServiceName}.", serviceName);
      return true;
    }
  }

  [SupportedOSPlatform("windows")]
  public void SetPromptOnSecureDesktop(bool enabled)
  {
    try
    {
      if (!elevation.IsElevated())
      {
        return;
      }

      using var subkey =
        Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", true);
      subkey?.SetValue("PromptOnSecureDesktop", enabled ? 1 : 0, RegistryValueKind.DWord);
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while setting PromptOnSecureDesktop.");
    }
  }

  [SupportedOSPlatform("windows")]
  public void SetServiceEnvironmentVariable(string serviceName, string variableName, string value)
  {
    try
    {
      using var baseKey =
        Registry.LocalMachine.OpenSubKey(GetServiceKeyPath(serviceName), true);

      if (baseKey is null)
      {
        logger.LogWarning("Service registry key not found: {ServiceName}", serviceName);
        return;
      }

      var existing = (string[]?)baseKey.GetValue("Environment");
      var entry = $"{variableName}={value}";
      var newValues = existing is null
        ? new[] { entry }
        : [.. existing.Where(v => !v.StartsWith($"{variableName}=", StringComparison.OrdinalIgnoreCase)), entry];

      baseKey.SetValue("Environment", newValues, RegistryValueKind.MultiString);
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while setting service environment variable.");
    }
  }

  [SupportedOSPlatform("windows")]
  public void SetSoftwareSasGeneration(bool isEnabled)
  {
    try
    {
      // Set Secure Attention Sequence policy to allow app to simulate Ctrl + Alt + Del.
      using var subkey =
        Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", true);

      if (isEnabled)
      {
        subkey?.SetValue("SoftwareSASGeneration", "3", RegistryValueKind.DWord);
      }
      else
      {
        subkey?.DeleteValue("SoftwareSASGeneration", false);
      }
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Error while enabling SoftwareSASGeneration.");
    }
  }

  private static string GetServiceKeyPath(string serviceName) =>
    $@"SYSTEM\CurrentControlSet\Services\{serviceName}";
}
