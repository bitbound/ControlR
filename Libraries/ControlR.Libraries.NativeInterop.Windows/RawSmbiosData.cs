using System.Buffers.Binary;

namespace ControlR.Libraries.NativeInterop.Windows;

/// <summary>
///   Decodes the RawSMBIOSData block that GetSystemFirmwareTable returns with the RSMB provider.
/// </summary>
public static class RawSmbiosData
{
  private const byte EndOfTableType = 127;
  private const int HeaderLength = 8;
  private const int StructureHeaderLength = 4;
  private const byte SystemInformationType = 1;
  private const int SystemInformationUuidEnd = SystemInformationUuidOffset + 16;
  private const int SystemInformationUuidOffset = 8;

  public static bool TryReadSystemUuid(ReadOnlySpan<byte> table, out Guid uuid)
  {
    uuid = default;

    if (table.Length < HeaderLength)
    {
      return false;
    }

    var declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(table.Slice(4, 4));

    if (declaredLength > table.Length - HeaderLength)
    {
      return false;
    }

    var structures = table.Slice(HeaderLength, (int)declaredLength);
    var offset = 0;

    while (offset + StructureHeaderLength <= structures.Length)
    {
      var type = structures[offset];
      var length = structures[offset + 1];

      if (length < StructureHeaderLength || offset + length > structures.Length)
      {
        return false;
      }

      if (type == EndOfTableType)
      {
        return false;
      }

      if (type == SystemInformationType)
      {
        if (length < SystemInformationUuidEnd)
        {
          return false;
        }

        // SMBIOS 2.6 and later lay out the first three fields exactly as the Guid byte constructor reads them.
        uuid = new Guid(structures.Slice(offset + SystemInformationUuidOffset, 16));
        return true;
      }

      var next = SkipStringSet(structures, offset + length);

      if (next < 0)
      {
        return false;
      }

      offset = next;
    }

    return false;
  }

  /// <summary>
  ///   A string set ends with an empty string, so two consecutive terminators mark its end.
  /// </summary>
  private static int SkipStringSet(ReadOnlySpan<byte> structures, int offset)
  {
    var terminators = 0;
    var cursor = offset;

    while (cursor < structures.Length && terminators < 2)
    {
      terminators = structures[cursor++] == 0 ? terminators + 1 : 0;
    }

    return terminators == 2 ? cursor : -1;
  }
}
