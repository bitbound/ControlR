using System.Text.Json;
using System.Text.Json.Serialization;
using ControlR.DesktopClient.Common.Startup;
using ControlR.Libraries.Avalonia.Theming;
using ControlR.Libraries.Branding;
using ControlR.Libraries.Shared.Constants;
using Microsoft.Extensions.Logging;

namespace ControlR.Assist.Services;

public class AssistAppSettings
{
  public string? Language { get; set; }

  /// <summary>
  /// The last server the app connected to, in scheme://host[:port] form.
  /// </summary>
  public string? ServerUrl { get; set; }

  /// <summary>
  /// The tenant chosen for <see cref="ServerUrl"/>, saved beside it so reconnecting to the same
  /// server does not ask again while that tenant is still offered.
  /// </summary>
  public Guid? TenantId { get; set; }

  public AvaloniaThemeMode Theme { get; set; } = AvaloniaThemeMode.System;
}

public interface IAssistSettingsService
{
  string? GetLanguage();
  AssistAppSettings GetSettings();
  AvaloniaThemeMode GetThemeMode();
  Task SaveAsync(AssistAppSettings settings, CancellationToken cancellationToken);
  void SetLanguage(string? language);
  void SetThemeMode(AvaloniaThemeMode mode);
}

public sealed class AssistSettingsService(ILogger<AssistSettingsService> logger) : IAssistSettingsService
{
  private static readonly string _settingsDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    InstallPathNames.UnixDirectoryTail(BrandingConstants.Publisher, BrandingConstants.BrandName),
    "Assist");
  private static readonly string _settingsPath = Path.Combine(_settingsDirectory, "settings.json");

  private readonly ILogger<AssistSettingsService> _logger = logger;
  private readonly Lock _writeLock = new();

  /// <summary>
  /// Where the app writes its settings file.
  /// </summary>
  public static string AppDataDirectoryPath => _settingsDirectory;

  /// <summary>
  /// The log lives under a per-instance directory, so two Assist installs on one machine cannot
  /// write the same file. Only the log is instance-scoped; settings stay in
  /// <see cref="AppDataDirectoryPath"/>.
  /// </summary>
  public static string GetLogFilePath(string? instanceId, string? installDirectoryName) =>
    Path.Combine(
      _settingsDirectory,
      GetEffectiveInstanceId(instanceId, installDirectoryName),
      "assist.log");

  public static string LogFilePath =>
    GetLogFilePath(
      ArgsParser.GetArgValue<string?>("instance-id", defaultValue: string.Empty),
      Path.GetFileName(Path.GetDirectoryName(Environment.ProcessPath)));

  // The app has no launcher to hand it an instance id the way the agent hands one to the desktop
  // client, so the install directory is the fallback that still separates two same-brand installs.
  private static string GetEffectiveInstanceId(string? instanceId, string? installDirectoryName)
  {
    if (!string.IsNullOrWhiteSpace(instanceId))
    {
      return instanceId;
    }

    return string.IsNullOrWhiteSpace(installDirectoryName)
      ? AppConstants.DefaultInstanceId
      : installDirectoryName;
  }

  /// <summary>
  /// Reads only the saved language, for the one caller that needs it before the app container and
  /// its logging exist. A file that cannot be read leaves the app in the system language.
  /// </summary>
  public static string? ReadSavedLanguage()
  {
    try
    {
      if (!File.Exists(_settingsPath))
      {
        return null;
      }

      var settings = JsonSerializer.Deserialize(
        File.ReadAllText(_settingsPath),
        AssistSettingsJsonContext.Default.AssistAppSettings);

      return string.IsNullOrWhiteSpace(settings?.Language) ? null : settings.Language;
    }
    catch (Exception)
    {
      return null;
    }
  }

  public string? GetLanguage()
  {
    var language = GetSettings().Language;
    return string.IsNullOrWhiteSpace(language) ? null : language;
  }

  public AssistAppSettings GetSettings()
  {
    try
    {
      if (!File.Exists(_settingsPath))
      {
        return new AssistAppSettings();
      }

      var json = File.ReadAllText(_settingsPath);
      var settings = JsonSerializer.Deserialize(json, AssistSettingsJsonContext.Default.AssistAppSettings)
        ?? new AssistAppSettings();

      return settings;
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to read assist settings from {Path}.", _settingsPath);
      return new AssistAppSettings();
    }
  }

  public AvaloniaThemeMode GetThemeMode() => GetSettings().Theme;

  public Task SaveAsync(AssistAppSettings settings, CancellationToken cancellationToken)
  {
    Save(settings);
    return Task.CompletedTask;
  }

  public void SetLanguage(string? language)
  {
    var settings = GetSettings();
    settings.Language = language;
    Save(settings);
  }

  public void SetThemeMode(AvaloniaThemeMode mode)
  {
    var settings = GetSettings();
    settings.Theme = mode;
    Save(settings);
  }

  // The write is synchronous because the lock scope cannot span an await.
  private void Save(AssistAppSettings settings)
  {
    try
    {
      var json = JsonSerializer.Serialize(settings, AssistSettingsJsonContext.Default.AssistAppSettings);

      using (_writeLock.EnterScope())
      {
        Directory.CreateDirectory(_settingsDirectory);
        File.WriteAllText(_settingsPath, json);
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to save assist settings to {Path}.", _settingsPath);
    }
  }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AssistAppSettings))]
internal partial class AssistSettingsJsonContext : JsonSerializerContext;
