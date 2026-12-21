using ControlR.Agent.Shared.Models;

namespace ControlR.Agent.Shared.Tests;

public class MachineUuidTests
{
  private const string DellUuid = "4c4c4544-0042-5a10-8037-b1c04f4d3532";

  [Fact]
  public void FromRaw_WhenGuidShapedWithUppercaseAndBraces_ReturnsLowercaseDashed()
  {
    var result = MachineUuid.FromRaw($"{{{DellUuid.ToUpperInvariant()}}}\n", MachineUuid.Sources.IOKit);

    Assert.Equal(DellUuid, result.Value);
    Assert.Equal(MachineUuid.Sources.IOKit, result.Source);
  }

  [Fact]
  public void FromRaw_WhenLongerThanTheColumn_ReturnsNullWithTheSource()
  {
    var raw = new string('x', MachineUuid.MaxValueLength + 1);

    var result = MachineUuid.FromRaw(raw, MachineUuid.Sources.Dmi);

    Assert.Null(result.Value);
    Assert.Equal(MachineUuid.Sources.Dmi, result.Source);
  }

  [Theory]
  [InlineData("00000000-0000-0000-0000-000000000000")]
  [InlineData("00000000000000000000000000000000")]
  [InlineData("03000201-0300-0201-0300-020103000201")]
  [InlineData("uninitialized")]
  [InlineData("   ")]
  [InlineData(null)]
  public void FromRaw_WhenPlaceholderOrEmpty_ReturnsNullWithTheSource(string? raw)
  {
    var result = MachineUuid.FromRaw(raw, MachineUuid.Sources.Smbios);

    Assert.Null(result.Value);
    Assert.Equal(MachineUuid.Sources.Smbios, result.Source);
  }

  [Fact]
  public void FromRaw_WhenThirtyTwoHexMachineId_ReturnsDashedForm()
  {
    var result = MachineUuid.FromRaw("0123456789abcdef0123456789abcdef", MachineUuid.Sources.MachineId);

    Assert.Equal("01234567-89ab-cdef-0123-456789abcdef", result.Value);
  }

  [Fact]
  public void FromRaw_WhenUntrimmedNonGuidText_ReturnsTheTrimmedText()
  {
    var result = MachineUuid.FromRaw(" board-serial-42\n", MachineUuid.Sources.Dmi);

    Assert.Equal("board-serial-42", result.Value);
  }
}
