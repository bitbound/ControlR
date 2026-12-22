using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

#pragma warning disable IDE0079 // Remove unnecessary suppression
#pragma warning disable SYSLIB1054 // Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time
#pragma warning disable CA1401 // P/Invokes should not be visible

namespace ControlR.Libraries.NativeInterop.Unix.Mac;

[SupportedOSPlatform("macos")]
public static class IOKit
{
  private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
  private const string IOKitFramework = "/System/Library/Frameworks/IOKit.framework/IOKit";
  private const uint KcfStringEncodingUtf8 = 0x08000100;
  private const uint KioMainPortDefault = 0;

  public static string? GetPlatformUuid()
  {
    // IOServiceGetMatchingService consumes the matching dictionary, so it is never released here.
    var matching = IOServiceMatching("IOPlatformExpertDevice");

    if (matching == nint.Zero)
    {
      return null;
    }

    var service = IOServiceGetMatchingService(KioMainPortDefault, matching);

    if (service == 0)
    {
      return null;
    }

    try
    {
      var key = CFStringCreateWithCString(nint.Zero, "IOPlatformUUID", KcfStringEncodingUtf8);

      if (key == nint.Zero)
      {
        return null;
      }

      try
      {
        var property = IORegistryEntryCreateCFProperty(service, key, nint.Zero, 0);

        if (property == nint.Zero)
        {
          return null;
        }

        try
        {
          return CFGetTypeID(property) == CFStringGetTypeID()
            ? CopyUtf8String(property)
            : null;
        }
        finally
        {
          CFRelease(property);
        }
      }
      finally
      {
        CFRelease(key);
      }
    }
    finally
    {
      _ = IOObjectRelease(service);
    }
  }

  private static string? CopyUtf8String(nint cfString)
  {
    // CFStringGetLength counts UTF-16 units. UTF-8 needs at most three bytes per unit.
    var length = (int)CFStringGetLength(cfString);
    var buffer = new byte[length * 3 + 1];

    if (CFStringGetCString(cfString, buffer, buffer.Length, KcfStringEncodingUtf8) == 0)
    {
      return null;
    }

    var terminator = Array.IndexOf(buffer, (byte)0);

    return Encoding.UTF8.GetString(buffer, 0, terminator < 0 ? buffer.Length : terminator);
  }

  [DllImport(CoreFoundationFramework)]
  private static extern nuint CFGetTypeID(nint cf);

  [DllImport(CoreFoundationFramework)]
  private static extern void CFRelease(nint cf);

  [DllImport(CoreFoundationFramework, CharSet = CharSet.Ansi)]
  private static extern nint CFStringCreateWithCString(nint allocator, string cString, uint encoding);

  [DllImport(CoreFoundationFramework)]
  private static extern byte CFStringGetCString(nint theString, byte[] buffer, nint bufferLength, uint encoding);

  [DllImport(CoreFoundationFramework)]
  private static extern nint CFStringGetLength(nint theString);

  [DllImport(CoreFoundationFramework)]
  private static extern nuint CFStringGetTypeID();

  [DllImport(IOKitFramework)]
  private static extern int IOObjectRelease(uint obj);

  [DllImport(IOKitFramework)]
  private static extern nint IORegistryEntryCreateCFProperty(uint entry, nint key, nint allocator, uint options);

  [DllImport(IOKitFramework)]
  private static extern uint IOServiceGetMatchingService(uint mainPort, nint matching);

  [DllImport(IOKitFramework, CharSet = CharSet.Ansi)]
  private static extern nint IOServiceMatching(string name);
}
