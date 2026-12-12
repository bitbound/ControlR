using Avalonia;
using Avalonia.Styling;

namespace ControlR.DesktopClient.Services;

public interface IThemeProvider
{
  event EventHandler? ThemeChanged;
  ThemeVariant CurrentTheme { get; }
  AvaloniaThemeMode CurrentThemeMode { get; }
  void SetThemeMode(AvaloniaThemeMode mode);
  void ToggleTheme();
}

/// <summary>
/// Provides theme management functionality for the application.
/// </summary>
/// <remarks>
/// Automatic theme detection is disabled.
/// On Windows it fails due to being launched from the service in session 0.
/// Wayland has other issues that may be resolved later when support improves in Avalonia.
/// </remarks>
/// <param name="settingsStore"></param>
public class ThemeProvider(IDesktopSettingsStore settingsStore) : IThemeProvider
{
  private readonly IDesktopSettingsStore _settingsStore = settingsStore;
  private AvaloniaThemeMode _currentThemeMode = settingsStore.Current.Theme;

  public event EventHandler? ThemeChanged;

  public ThemeVariant CurrentTheme =>
    _currentThemeMode switch
    {
      AvaloniaThemeMode.Light => ThemeVariant.Light,
      AvaloniaThemeMode.Dark => ThemeVariant.Dark,
      _ => ThemeVariant.Default
    };

  public AvaloniaThemeMode CurrentThemeMode
  {
    get => _currentThemeMode;
    private set
    {
      if (_currentThemeMode != value)
      {
        _currentThemeMode = value;
        _settingsStore.SetTheme(value);
        ApplyTheme();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
      }
    }
  }
  public void SetThemeMode(AvaloniaThemeMode mode)
  {
    CurrentThemeMode = mode;
  }

  public void ToggleTheme()
  {
    CurrentThemeMode = _currentThemeMode switch
    {
      AvaloniaThemeMode.Light => AvaloniaThemeMode.Dark,
      AvaloniaThemeMode.Dark => AvaloniaThemeMode.Light,
      _ => AvaloniaThemeMode.Dark
    };
  }

  private void ApplyTheme()
  {
    Application.Current?.RequestedThemeVariant = CurrentTheme;
  }
}