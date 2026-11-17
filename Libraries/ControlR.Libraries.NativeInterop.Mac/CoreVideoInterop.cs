using System.Runtime.InteropServices;

namespace ControlR.Libraries.NativeInterop.Mac;

public static class CoreVideoInterop
{
  private const string CoreVideoFramework = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

  [DllImport(CoreVideoFramework, EntryPoint = "CVDisplayLinkCreateWithActiveCGDisplays")]
  public static extern int CVDisplayLinkCreateWithActiveCGDisplays(out nint displayLink);

  [DllImport(CoreVideoFramework, EntryPoint = "CVDisplayLinkRelease")]
  public static extern void CVDisplayLinkRelease(nint displayLink);
}
