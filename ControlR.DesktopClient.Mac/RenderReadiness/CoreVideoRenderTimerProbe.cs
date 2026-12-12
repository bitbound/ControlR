using ControlR.Libraries.NativeInterop.Mac;

namespace ControlR.DesktopClient.Mac.RenderReadiness;

/// <summary>
///   Makes the same CoreVideo call Avalonia uses to build its render timer, so readiness is that
///   call's verdict rather than a guess about whether a display is awake.
/// </summary>
public static class CoreVideoRenderTimerProbe
{
  public static bool IsReady()
  {
    // Left at zero deliberately: CoreVideo does not write the handle when creation fails, and
    // releasing a garbage handle would fault instead of reporting the failure.
    nint displayLink = 0;

    try
    {
      return CoreVideoInterop.CVDisplayLinkCreateWithActiveCGDisplays(out displayLink) == 0;
    }
    finally
    {
      if (displayLink != 0)
      {
        CoreVideoInterop.CVDisplayLinkRelease(displayLink);
      }
    }
  }
}
