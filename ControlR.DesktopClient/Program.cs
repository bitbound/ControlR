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
  ///   Exit code for a startup this process cannot recover from. Distinguishable from a crash in
  ///   the service logs.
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
      // AppBuilder has process-wide static state that refuses a second setup, and the lifetime's
      // Start does not repeat the work that failed. Recovery means a new process, so the render
      // timer failure below exits instead of retrying.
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
  ///   True when any exception in the tree came from Avalonia's native render timer registration.
  /// </summary>
  private static bool IsRenderTimerFailure(Exception ex)
  {
    var pending = new Stack<Exception>();
    pending.Push(ex);

    while (pending.Count > 0)
    {
      var current = pending.Pop();

      if (current.Message.Contains("RenderTimer", StringComparison.Ordinal))
      {
        return true;
      }

      if (current.InnerException is { } inner)
      {
        pending.Push(inner);
      }

      if (current is AggregateException aggregate)
      {
        foreach (var innerException in aggregate.InnerExceptions)
        {
          pending.Push(innerException);
        }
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

  /// <summary>
  ///   Parks until a render timer could be created. Avalonia's macOS setup calls
  ///   <c>CVDisplayLinkCreateWithActiveCGDisplays</c>, which fails with native code -6661 while no
  ///   display is active, and that failure cannot be undone in this process. Waiting here keeps a
  ///   transient condition from costing a startup attempt and a service restart.
  /// </summary>
  private static void WaitForRenderTimer()
  {
#if IS_MACOS
    if (!OperatingSystem.IsMacOS())
    {
      return;
    }

    var gate = new RenderTimerReadinessGate(
      ControlR.DesktopClient.Mac.Services.CoreVideoRenderTimerProbe.IsReady,
      TimeProvider.System);

    RenderTimerReadinessOutcome outcome;
    try
    {
      outcome = gate
        .WaitUntilReady(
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
    }
    catch (Exception ex)
    {
      // A throwing probe leaves no way to judge readiness, so this is the same unrecoverable
      // startup as a timed-out wait.
      Log.Fatal(ex, "The render timer readiness probe failed. Exiting so the service manager restarts the client.");
      Environment.Exit(RenderTimerUnavailableExitCode);
      return;
    }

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
}
