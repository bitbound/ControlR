using ControlR.Agent.Shared.Models;
using ControlR.Agent.Shared.Services.Linux;
using ControlR.Libraries.TestingUtilities.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Agent.Shared.Tests;

public class DeviceInfoProviderLinuxTests
{
  private const string DmiPath = "/sys/class/dmi/id/product_uuid";
  private const string MachineIdPath = "/etc/machine-id";

  [Fact]
  public void ReadMachineUuid_WhenFirmwareFileHoldsAUuid_ReturnsItWithTheDmiSource()
  {
    var fileSystem = new FakeFileSystem();
    fileSystem.AddFile(DmiPath, "4C4C4544-0042-5A10-8037-B1C04F4D3532\n");
    fileSystem.AddFile(MachineIdPath, "0123456789abcdef0123456789abcdef\n");

    var result = DeviceInfoProviderLinux.ReadMachineUuid(fileSystem, NullLogger.Instance, DmiPath, MachineIdPath);

    Assert.Equal("4c4c4544-0042-5a10-8037-b1c04f4d3532", result.Value);
    Assert.Equal(MachineUuid.Sources.Dmi, result.Source);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("00000000-0000-0000-0000-000000000000")]
  public void ReadMachineUuid_WhenFirmwareFileIsMissingOrAPlaceholder_FallsBackToTheInstallationId(string? firmware)
  {
    var fileSystem = new FakeFileSystem();

    if (firmware is not null)
    {
      fileSystem.AddFile(DmiPath, firmware);
    }

    fileSystem.AddFile(MachineIdPath, "0123456789abcdef0123456789abcdef\n");

    var result = DeviceInfoProviderLinux.ReadMachineUuid(fileSystem, NullLogger.Instance, DmiPath, MachineIdPath);

    Assert.Equal("01234567-89ab-cdef-0123-456789abcdef", result.Value);
    Assert.Equal(MachineUuid.Sources.MachineId, result.Source);
  }

  [Fact]
  public void ReadMachineUuid_WhenNeitherFileExists_ReturnsNone()
  {
    var result = DeviceInfoProviderLinux.ReadMachineUuid(new FakeFileSystem(), NullLogger.Instance, DmiPath, MachineIdPath);

    Assert.Null(result.Value);
    Assert.Equal(MachineUuid.Sources.None, result.Source);
  }
}
