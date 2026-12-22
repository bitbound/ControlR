using System.Runtime.InteropServices;

namespace ControlR.Libraries.NativeInterop.Mac;

public static class SystemInterop
{
  private const string LibSystem = "/usr/lib/libSystem.dylib";

  public static string? GetOSProductVersion()
  {
    var length = (nint)0;
    if (SysCtlByName("kern.osproductversion", 0, ref length, 0, 0) != 0 || length == 0)
    {
      return null;
    }

    var buffer = Marshal.AllocHGlobal(length);
    try
    {
      return SysCtlByName("kern.osproductversion", buffer, ref length, 0, 0) == 0
        ? Marshal.PtrToStringUTF8(buffer)
        : null;
    }
    finally
    {
      Marshal.FreeHGlobal(buffer);
    }
  }

  [DllImport(LibSystem, EntryPoint = "sysctlbyname")]
  private static extern int SysCtlByName(string name, nint oldp, ref nint oldlen, nint newp, nint newlen);
}