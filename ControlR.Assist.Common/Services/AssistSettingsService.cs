using System.Text.Json;
using System.Text.Json.Serialization;
using ControlR.DesktopClient.Common.Startup;
using ControlR.Libraries.Avalonia.Theming;
using ControlR.Libraries.Branding;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Shared.DataValidation;
using ControlR.Libraries.Shared.Extensions;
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
  /// The directory holding this process's log files. The file name carries the process id, so two
  /// running copies never write the same file. An explicit instance id gives the log its own
  /// directory. Settings stay in <see cref="AppDataDirectoryPath"/>.
  /// </summary>
  public static string LogDirectoryPath =>
    GetLogDirectoryPath(ArgsParser.GetArgValue<string?>("instance-id", defaultValue: string.Empty));

  public static string LogFilePath =>
    Path.Combine(LogDirectoryPath, $"assist-{Environment.ProcessId}-.log");

  public static string GetLogDirectoryPath(string? instanceId) =>
    Path.Combine(_settingsDirectory, GetEffectiveInstanceId(instanceId));

  // A command-line id that fails validation falls back to the default, so it cannot move the log
  // outside the settings directory or crash the sink's directory creation.
  private static string GetEffectiveInstanceId(string? instanceId)
  {
    var candidate = instanceId?.Trim();

    return !string.IsNullOrWhiteSpace(candidate) && Validators.ValidateInstanceId(candidate) is null
      ? candidate.SanitizeForFileSystem()
      : AppConstants.DefaultInstanceId;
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
