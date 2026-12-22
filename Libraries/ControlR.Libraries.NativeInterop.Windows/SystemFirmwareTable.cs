using System.Runtime.InteropServices;
using System.Runtime.Versioning;

#pragma warning disable IDE0079 // Remove unnecessary suppression
#pragma warning disable SYSLIB1054 // Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time
#pragma warning disable CA1401 // P/Invokes should not be visible

namespace ControlR.Libraries.NativeInterop.Windows;

[SupportedOSPlatform("windows")]
public static class SystemFirmwareTable
{
  private const uint RawSmbiosProvider = 0x52534D42;

  public static byte[]? GetRawSmbiosData()
  {
    var size = GetSystemFirmwareTable(RawSmbiosProvider, 0, null, 0);

    if (size == 0)
    {
      return null;
    }

    var buffer = new byte[size];
    var written = GetSystemFirmwareTable(RawSmbiosProvider, 0, buffer, size);

    return written == 0 ? null : buffer[..(int)written];
  }

  [DllImport("kernel32.dll", SetLastError = false)]
  private static extern uint GetSystemFirmwareTable(
    uint firmwareTableProvider,
    uint firmwareTableId,
    byte[]? firmwareTableBuffer,
    uint bufferSize);
}
