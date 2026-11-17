using ControlR.DesktopClient.Common.Services;
using ControlR.Libraries.NativeInterop.Mac;

namespace ControlR.DesktopClient.Mac.Services;

/// <summary>
///   Asks the same CoreVideo call Avalonia makes to build its render timer, so readiness is decided
///   by that call rather than by a guess about whether a display is awake.
/// </summary>
public sealed class CoreVideoRenderTimerReadinessProbe : IRenderTimerReadinessProbe
{
  public bool IsReady()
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
