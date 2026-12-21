using ControlR.Agent.Shared.Models;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.Shared.Services.Processes;

namespace ControlR.Agent.Shared.Services.Linux;

public class DeviceInfoProviderLinux(
  IProcessManager processInvoker,
  IFileSystem fileSystem,
  ISystemEnvironment environmentHelper,
  ICpuUtilizationSampler cpuUtilizationSampler,
  IOptionsAccessor optionsAccessor,
  ILogger<DeviceInfoProviderLinux> logger)
  : DeviceInfoProviderBase(fileSystem, environmentHelper, cpuUtilizationSampler, optionsAccessor, logger), IDeviceInfoProvider
{
  private const string DmiProductUuidPath = "/sys/class/dmi/id/product_uuid";
  private const string MachineIdPath = "/etc/machine-id";

  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly ILogger<DeviceInfoProviderLinux> _logger = logger;
  private readonly IProcessManager _processInvoker = processInvoker;

  internal static MachineUuid ReadMachineUuid(
    IFileSystem fileSystem,
    ILogger logger,
    string dmiProductUuidPath,
    string machineIdPath)
  {
    var firmware = ReadIdentifierFile(fileSystem, logger, dmiProductUuidPath, MachineUuid.Sources.Dmi);

    // A placeholder from the firmware table is not a value, so the installation id is still the
    // better answer.
    if (firmware is { Value: not null })
    {
      return firmware.Value;
    }

    return ReadIdentifierFile(fileSystem, logger, machineIdPath, MachineUuid.Sources.MachineId) ?? MachineUuid.None;
  }

  protected override async Task<string[]> GetCurrentUsers()
  {
    var result = await _processInvoker.GetProcessOutput("users", "");
    if (result.IsSuccess)
    {
      return [.. result.Value
        .Split()
        .Select(x => x.Trim())
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct()];
    }

    _logger.LogResult(result);
    return [];
  }

  protected override MachineUuid GetMachineUuid()
  {
    return ReadMachineUuid(_fileSystem, _logger, DmiProductUuidPath, MachineIdPath);
  }

  protected override async Task<MemoryInfo> GetMemoryInGb()
  {
    try
    {
      var result = await _processInvoker.GetProcessOutput("cat", "/proc/meminfo");

      if (!result.IsSuccess)
      {
        _logger.LogResult(result);
        return new MemoryInfo(0, 0);
      }

      var resultsArr = result.Value.Split("\n".ToCharArray());
      var freeKb = resultsArr
        .FirstOrDefault(x => x.Trim().StartsWith("MemAvailable"))?
        .Trim()
        .Split(" ".ToCharArray(), 2)
        .Last() // 9168236 kB
        .Trim()
        .Split(' ')
        .First(); // 9168236

      var totalKb = resultsArr
        .FirstOrDefault(x => x.Trim().StartsWith("MemTotal"))?
        .Trim()
        .Split(" ".ToCharArray(), 2)
        .Last() // 16637468 kB
        .Trim()
        .Split(' ')
        .First(); // 16637468

      if (double.TryParse(freeKb, out var freeKbDouble) &&
          double.TryParse(totalKb, out var totalKbDouble))
      {
        var freeGb = Math.Round(freeKbDouble / 1024 / 1024, 2);
        var totalGb = Math.Round(totalKbDouble / 1024 / 1024, 2);

        return new MemoryInfo(totalGb - freeGb, totalGb);
      }

      return new MemoryInfo(0, 0);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting device memory.");
      return new MemoryInfo(0, 0);
    }
  }

  private static MachineUuid? ReadIdentifierFile(IFileSystem fileSystem, ILogger logger, string path, string source)
  {
    try
    {
      return fileSystem.FileExists(path)
        ? MachineUuid.FromRaw(fileSystem.ReadAllText(path), source)
        : null;
    }
    catch (Exception ex)
    {
      // Unreadable is the ordinary case for the firmware file, which is root-only on most distros.
      logger.LogDebug(ex, "Could not read a machine identifier from {Path}.", path);
      return null;
    }
  }
}
