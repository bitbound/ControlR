using Avalonia;

namespace ControlR.WebRtcChatExample.Desktop;

internal static class Program
{
  public static AppBuilder BuildAvaloniaApp(bool x11Available)
  {
    var appBuilder = AppBuilder.Configure<App>().UsePlatformDetect();

#if IS_LINUX
    // Experimental as of Avalonia 12.1, so UsePlatformDetect() does not pick it up. Falls back to
    // X11 when no usable Wayland compositor is available.
    if (!x11Available)
    {
      appBuilder = appBuilder.UseWaylandWithFallback();
    }
#endif

    return appBuilder.WithInterFont().LogToTrace();
  }

  // Initialization code. Don't use Avalonia or third-party APIs before Main starts the lifetime.
  [STAThread]
  public static void Main(string[] args) =>
    BuildAvaloniaApp(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
      .StartWithClassicDesktopLifetime(args);
}
