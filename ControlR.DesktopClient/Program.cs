using Avalonia;
using ControlR.DesktopClient.Common.Startup;
using ControlR.DesktopClient.Services;
using ControlR.Libraries.Branding;
using Serilog;

namespace ControlR.DesktopClient;

// ReSharper disable once ClassNeverInstantiated.Global
internal sealed class Program
{
  /// <summary>
  ///   Exit code for a startup this process cannot recover from on its own, leaving the restart to
  ///   the service manager. Chosen to be distinguishable from a crash in the service logs.
  /// </summary>
  private const int RenderTimerUnavailableExitCode = 75;

  // Avalonia configuration. Don't remove. Also used by visual designer.
  public static AppBuilder BuildAvaloniaApp(bool x11Available)
  {
    var appbuilder = AppBuilder
      .Configure<App>()
      .UsePlatformDetect();

#if IS_LINUX
      // Experimental as of Avalonia 12.1, so UsePlatformDetect() does not pick it up.
      // Falls back to X11 when no usable Wayland compositor is available.
      if (!x11Available)
      {
        appbuilder = appbuilder.UseWaylandWithFallback();
      }
#endif

    return appbuilder
      .WithInterFont()
#if DEBUG
      .WithDeveloperTools()
#endif
      .LogToTrace()
      .With(new MacOSPlatformOptions()
      {
        ShowInDock = false
      });
  }

  // Initialization code. Don't use any Avalonia, third-party APIs or any
  // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
  // yet and stuff might break.
  [STAThread]
  public static void Main(string[] args)
  {
    var x11Available = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
    var waylandAvailable = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    UseBootstrapLogger();
    UsePersistedCulture();
    UseLinuxDisplayGuard(x11Available, waylandAvailable);

    WaitForRenderTimer();

    try
    {
      // Setup runs exactly once. AppBuilder keeps process-wide static state that refuses a second
      // setup, and the lifetime's Start does not repeat the work that failed, so re-entering any of
      // it from here leaves a process that pumps its dispatcher but never finished initializing -
      // alive, useless, and reported healthy by both the service manager and the agent. Recovery
      // means a new process, which is why the render timer failure below exits instead of retrying.
      BuildAvaloniaApp(x11Available).StartWithClassicDesktopLifetime(args);
    }
    catch (Exception ex) when (IsRenderTimerFailure(ex))
    {
      Log.Fatal(
        ex,
        "Avalonia could not start the render timer. Exiting so the service manager restarts the client.");
      Environment.Exit(RenderTimerUnavailableExitCode);
    }
    catch (Exception ex)
    {
      Log.Fatal(ex, "A fatal error occurred.");
      throw;
    }
  }

  /// <summary>
  ///   Parks before Avalonia starts until a render timer could actually be created.
  /// </summary>
  /// <remarks>
  ///   Avalonia builds the macOS render timer from <c>CVDisplayLinkCreateWithActiveCGDisplays</c>
  ///   during setup, which fails with native code -6661 while no display is active - a sleeping
  ///   panel, or a machine that booted into a headless state. Setup cannot be repeated in this
  ///   process, so waiting here keeps a transient condition from costing a whole startup attempt, a
  ///   stack trace and a service restart each time it occurs.
  /// </remarks>
  private static void WaitForRenderTimer()
  {
#if IS_MACOS
    if (!OperatingSystem.IsMacOS())
    {
      return;
    }

    var gate = new ControlR.DesktopClient.Common.Services.RenderTimerReadinessGate(
      new ControlR.DesktopClient.Mac.Services.CoreVideoRenderTimerReadinessProbe(),
      TimeProvider.System);

    var outcome = gate
      .WaitUntilReadyAsync(
        (delay, attempt) =>
        {
          if (attempt == 1)
          {
            Log.Warning(
              "No active display for the render timer. Waiting before starting Avalonia; retrying with a delay of {Delay} and backing off from there.",
              delay);
          }
        })
      .GetAwaiter()
      .GetResult();

    if (!outcome.Ready)
    {
      Log.Fatal(
        "Render timer still unavailable after {Attempts} attempts over {Elapsed}. Exiting so the service manager restarts the client.",
        outcome.Attempts,
        outcome.Elapsed);
      Environment.Exit(RenderTimerUnavailableExitCode);
    }

    if (outcome.Attempts > 1)
    {
      Log.Information(
        "Render timer became available after {Attempts} attempts over {Elapsed}.",
        outcome.Attempts,
        outcome.Elapsed);
    }
#endif
  }

  /// <summary>
  ///   True when the failure came from Avalonia's native render timer registration. Checked down
  ///   the whole chain because Avalonia surfaces this from deep inside platform initialization.
  /// </summary>
  private static bool IsRenderTimerFailure(Exception ex)
  {
    for (var current = ex; current is not null; current = current.InnerException)
    {
      if (current.Message.Contains("RenderTimer", StringComparison.Ordinal))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>
  ///   Points Serilog at a brand-named file under the temp directory until the real log path is
  ///   known. The real path depends on the session username, so it cannot be resolved before the
  ///   username lookup whose failures this logger records.
  /// </summary>
  private static void UseBootstrapLogger()
  {
    Log.Logger = new LoggerConfiguration()
      .WriteTo.File(
        Path.Combine(
          Path.GetTempPath(),
          InstallPathNames.UnixDirectoryTail(BrandingConstants.Publisher, BrandingConstants.BrandName),
          "Bootstrap.log"),
        rollingInterval: RollingInterval.Day)
      .CreateBootstrapLogger();
  }

  /// <summary>
  ///   On Linux, the desktop client requires either an X11 or Wayland display to be available.
  ///   This method checks for the presence of a display and exits the application if none is found.
  ///   The delay prevents the agent from restarting the desktop client in a tight loop when no display is available.
  /// </summary>
  private static void UseLinuxDisplayGuard(bool x11Available, bool waylandAvailable)
  {
    if (!OperatingSystem.IsLinux())
    {
      return;
    }

    if (x11Available || waylandAvailable)
    {
      return;
    }

    Log.Warning("No X11 or Wayland display detected. Exiting.");
    Thread.Sleep(30_000);
    Environment.Exit(1);
  }

  /// <summary>
  ///   Applies the saved language before Avalonia loads any XAML, since localized text binds once at load.
  /// </summary>
  private static void UsePersistedCulture()
  {
    try
    {
      var instanceId = ArgsParser.GetArgValue<string?>("instance-id", defaultValue: string.Empty);
      using var provider = StaticServiceProvider.CreateTemporaryProvider(instanceId);
      var language = provider.GetRequiredService<IDesktopSettingsStore>().Current.Language;

      if (string.IsNullOrWhiteSpace(language))
      {
        return;
      }

      Localization.SetCulture(language);
    }
    catch (Exception ex)
    {
      // Runs before Avalonia and before the real log path is known. Starting in the system language
      // is better than not starting, and the store reads the same file again once the real log exists.
      Log.Warning(ex, "Unable to apply the saved language.");
    }
  }
}
