using Avalonia;

namespace ControlR.AvaloniaViewerExample;

internal sealed class Program
{
  // Avalonia configuration, don't remove; also used by visual designer.
  public static AppBuilder BuildAvaloniaApp()
      => AppBuilder.Configure<App>()
          .UsePlatformDetect()
          .WithInterFont()
          .LogToTrace();

  // Don't use Avalonia, third-party APIs, or SynchronizationContext-reliant code before the desktop
  // lifetime starts. Things aren't initialized yet and might break.
  [STAThread]
  public static void Main(string[] args)
  {
    BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
  }
}
