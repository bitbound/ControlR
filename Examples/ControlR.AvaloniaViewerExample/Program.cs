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

  // SynchronizationContext-reliant code before the desktop lifetime starts: things aren't
  [STAThread]
  public static void Main(string[] args)
  {

    BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
  }
}
