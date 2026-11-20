using ControlR.Libraries.Avalonia.Theming;

namespace ControlR.Assist.Services.Settings;

public class AssistAppSettings
{
  public string? Language { get; set; }

  /// <summary>
  /// The last server the app connected to, in scheme://host[:port] form.
  /// </summary>
  public string? ServerUrl { get; set; }

  public AvaloniaThemeMode Theme { get; set; } = AvaloniaThemeMode.System;
}
