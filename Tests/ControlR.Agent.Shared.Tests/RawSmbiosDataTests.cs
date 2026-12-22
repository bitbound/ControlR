using System.Buffers.Binary;
using System.Text;
using ControlR.Libraries.NativeInterop.Windows;

namespace ControlR.Agent.Shared.Tests;

public class RawSmbiosDataTests
{
  private const string DellUuid = "4c4c4544-0042-5a10-8037-b1c04f4d3532";

  // Raw bytes as a Dell firmware table holds them. The first three fields are the Microsoft layout.
  private static readonly byte[] _dellUuidBytes =
  [
    0x44, 0x45, 0x4C, 0x4C, 0x42, 0x00, 0x10, 0x5A,
    0x80, 0x37, 0xB1, 0xC0, 0x4F, 0x4D, 0x35, 0x32
  ];

  [Fact]
  public void TryReadSystemUuid_WhenNoTypeOneStructureExists_ReturnsFalse()
  {
    var table = BuildTable(BiosStructureWithStrings(), EndOfTable());

    Assert.False(RawSmbiosData.TryReadSystemUuid(table, out _));
  }

  [Fact]
  public void TryReadSystemUuid_WhenTheBufferIsShorterThanTheDeclaredLength_ReturnsFalse()
  {
    var table = BuildTable(SystemInformation(_dellUuidBytes))[..^1];

    Assert.False(RawSmbiosData.TryReadSystemUuid(table, out _));
  }

  [Fact]
  public void TryReadSystemUuid_WhenTheBufferIsShorterThanTheHeader_ReturnsFalse()
  {
    Assert.False(RawSmbiosData.TryReadSystemUuid([0, 2, 9], out _));
  }

  [Fact]
  public void TryReadSystemUuid_WhenTheUuidIsAllZeros_ReturnsAnEmptyGuid()
  {
    var table = BuildTable(SystemInformation(new byte[16]));

    var found = RawSmbiosData.TryReadSystemUuid(table, out var uuid);

    Assert.True(found);
    Assert.Equal(Guid.Empty, uuid);
  }

  [Fact]
  public void TryReadSystemUuid_WhenTypeOneFollowsAStructureWithStringSet_ReturnsTheUuid()
  {
    var table = BuildTable(BiosStructureWithStrings(), SystemInformation(_dellUuidBytes), EndOfTable());

    var found = RawSmbiosData.TryReadSystemUuid(table, out var uuid);

    Assert.True(found);
    Assert.Equal(DellUuid, uuid.ToString("D"));
  }

  [Fact]
  public void TryReadSystemUuid_WhenTypeOneHasNoStringSet_ReturnsTheUuid()
  {
    var table = BuildTable(SystemInformation(_dellUuidBytes));

    var found = RawSmbiosData.TryReadSystemUuid(table, out var uuid);

    Assert.True(found);
    Assert.Equal(DellUuid, uuid.ToString("D"));
  }

  [Fact]
  public void TryReadSystemUuid_WhenTypeOneIsTooShortForAUuid_ReturnsFalse()
  {
    var table = BuildTable([1, 4, 1, 0, 0, 0]);

    Assert.False(RawSmbiosData.TryReadSystemUuid(table, out _));
  }

  private static byte[] BiosStructureWithStrings()
  {
    return
    [
      0, 0x12, 0, 0, // type 0, length 18, handle 0
      .. new byte[14],
      .. Encoding.ASCII.GetBytes("Vendor\0Version\0Date\0\0")
    ];
  }

  private static byte[] BuildTable(params byte[][] structures)
  {
    var body = structures.SelectMany(x => x).ToArray();
    var table = new byte[8 + body.Length];

    table[1] = 2;
    table[2] = 9;
    BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(4), (uint)body.Length);
    body.CopyTo(table, 8);

    return table;
  }

  private static byte[] EndOfTable() => [127, 4, 0, 0];

  private static byte[] SystemInformation(byte[] uuid)
  {
    return
    [
      1, 0x19, 1, 0, // type 1, length 25, handle 1
      1, 1, 1, 1, // manufacturer, product, version, serial string indices
      .. uuid,
      6, // wakeup type
      0, 0, // sku and family are not applicable
      0, 0 // empty string set
    ];
  }
}
