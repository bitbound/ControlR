using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ControlR.Agent.Shared.Constants;
using ControlR.Agent.Shared.Models;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Agent.Shared.Services.Base;

public abstract class DeviceInfoProviderBase(
  IFileSystem fileSystem,
  ISystemEnvironment systemEnvironment,
  ICpuUtilizationSampler cpuSampler,
  IOptionsAccessor optionsAccessor,
  ILogger<DeviceInfoProviderBase> logger)
{
 
  private readonly ICpuUtilizationSampler _cpuSampler = cpuSampler;
  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly ILogger<DeviceInfoProviderBase> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly ISystemEnvironment _systemEnvironment = systemEnvironment;
  private MachineUuid? _machineUuid;

  public async Task<DeviceUpdateRequestDto> GetDeviceInfo()
  {
    try
    {
      var systemDriveInfo = GetSystemDriveInfo();
      var memoryInfo = await GetMemoryInGb();
      var machineUuid = GetCachedMachineUuid();

      return new DeviceUpdateRequestDto(
        Id: _optionsAccessor.DeviceId,
        TenantId: _optionsAccessor.TenantId,
        Name: GetDeviceName(),
        AgentVersion: GetAgentVersion(),
        Is64Bit: _systemEnvironment.Is64Bit,
        OsArchitecture: RuntimeInformation.OSArchitecture,
        Platform: _systemEnvironment.Platform,
        OsDescription: RuntimeInformation.OSDescription,
        ProcessorCount: _systemEnvironment.ProcessorCount,
        CpuUtilization: _cpuSampler.CurrentUtilization,
        TotalMemory: memoryInfo.TotalMemory,
        TotalStorage: systemDriveInfo.TotalStorage,
        UsedMemory: memoryInfo.UsedMemory,
        UsedStorage: systemDriveInfo.UsedStorage,
        CurrentUsers: await GetCurrentUsers(),
        MacAddresses: [.. GetMacAddresses()],
        LocalIpV4: GetLocalIpV4(),
        LocalIpV6: GetLocalIpV6(),
        Drives: GetAllDrives(),
        DnsHostName: GetDnsHostName(),
        MachineUuid: machineUuid.Value,
        MachineUuidSource: machineUuid.Source
      );
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting device info.");
      throw;
    }
  }

  protected string GetAgentVersion()
  {
    var version = typeof(DeviceInfoProviderBase).Assembly.GetName().Version?.ToString();
    if (!string.IsNullOrWhiteSpace(version))
    {
      return version;
    }

    _logger.LogWarning("Failed to obtain agent version.");
    return "0.0.0.0";
  }

  protected IReadOnlyList<Drive> GetAllDrives()
  {
    try
    {
      return
      [
        .. _fileSystem.GetDrives()
          .Where(x => x.IsReady)
          .Where(x => x.DriveType == DriveType.Fixed)
          .Where(x => x.DriveFormat is not "squashfs" and not "overlay")
          .Where(x =>
            !FileSystemConstants.ExcludedDrivePrefixes.Any(prefix =>
              x.RootDirectory.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
          .Where(x => x.TotalSize > 0)
          .Select(x => new Drive
          {
            DriveFormat = x.DriveFormat,
            DriveType = x.DriveType,
            Name = x.Name,
            RootDirectory = x.RootDirectory.FullName,
            FreeSpace = x.TotalFreeSpace > 0
              ? Math.Round((double)x.TotalFreeSpace / 1024 / 1024 / 1024, 2)
              : 0,
            TotalSize = x.TotalSize > 0
              ? Math.Round((double)x.TotalSize / 1024 / 1024 / 1024, 2)
              : 0,
            VolumeLabel = x.VolumeLabel
          })
      ];
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting drive info.");
      return [];
    }
  }

  protected abstract Task<string[]> GetCurrentUsers();

  protected virtual string GetDeviceName()
  {
      return Environment.MachineName;
  }

  protected virtual string GetDnsHostName()
  {
    try
    {
      return Dns.GetHostName();
    }
    catch
    {
      return Environment.MachineName;
    }
  }

  protected abstract MachineUuid GetMachineUuid();

  protected abstract Task<MemoryInfo> GetMemoryInGb();

  protected StorageInfo GetSystemDriveInfo()
  {
    try
    {
      IFileSystemDrive? systemDrive;

      var allDrives = _fileSystem.GetDrives();

      if (_systemEnvironment.IsWindows())
      {
        var rootDir = Path.GetPathRoot(Environment.SystemDirectory) ?? string.Empty;

        systemDrive = allDrives.FirstOrDefault(x =>
          x.IsReady &&
          x.RootDirectory.FullName.Contains(rootDir));
      }
      else
      {
        systemDrive = allDrives.FirstOrDefault(x =>
          x.IsReady &&
          x.RootDirectory.FullName == Path.GetPathRoot(Environment.CurrentDirectory));
      }

      if (systemDrive is { TotalSize: > 0, TotalFreeSpace: > 0 })
      {
        var totalStorage = Math.Round((double)systemDrive.TotalSize / 1024 / 1024 / 1024, 2);
        var usedStorage =
          Math.Round(((double)systemDrive.TotalSize - systemDrive.TotalFreeSpace) / 1024 / 1024 / 1024, 2);

        return new StorageInfo(usedStorage, totalStorage);
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting system drive info.");
    }

    return new StorageInfo(0, 0);
  }

  private MachineUuid GetCachedMachineUuid()
  {
    // Firmware does not change while the machine runs, so the identifier is read once per process
    // and a failed read is not retried on every beat.
    _machineUuid ??= ReadMachineUuid();
    return _machineUuid.Value;
  }

  private string GetLocalIpV4()
  {
    try
    {
      var nics = NetworkInterface.GetAllNetworkInterfaces();

      var activeNic = nics
        .FirstOrDefault(c => c.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                             c.OperationalStatus == OperationalStatus.Up);

      if (activeNic != null)
      {
        var ipProperties = activeNic.GetIPProperties();
        var ipv4Address = ipProperties.UnicastAddresses
          .FirstOrDefault(addr => addr.Address.AddressFamily == AddressFamily.InterNetwork);

        if (ipv4Address != null)
        {
          return ipv4Address.Address.ToString();
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting local IPv4 address.");
    }

    return string.Empty;
  }

  private string GetLocalIpV6()
  {
    try
    {
      var nics = NetworkInterface.GetAllNetworkInterfaces();

      var activeNic = nics
        .FirstOrDefault(c => c.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                             c.OperationalStatus == OperationalStatus.Up);

      if (activeNic != null)
      {
        var ipProperties = activeNic.GetIPProperties();
        var ipv6Address = ipProperties.UnicastAddresses
          .FirstOrDefault(addr =>
            addr.Address is { AddressFamily: AddressFamily.InterNetworkV6, IsIPv6LinkLocal: false, IsIPv6SiteLocal: false, IsIPv6Teredo: false });

        if (ipv6Address != null)
        {
          return ipv6Address.Address.ToString();
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting local IPv6 address.");
    }

    return string.Empty;
  }

  private List<string> GetMacAddresses()
  {
    var macAddress = new List<string>();

    try
    {
      var nics = NetworkInterface.GetAllNetworkInterfaces();

      if (nics.Length == 0)
      {
        return macAddress;
      }

      var onlineNics = nics
        .Where(c =>
          c.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
          c.OperationalStatus == OperationalStatus.Up);

      foreach (var adapter in onlineNics)
      {
        var ipProperties = adapter.GetIPProperties();

        var unicastAddresses = ipProperties.UnicastAddresses;
        if (unicastAddresses.All(temp => temp.Address.AddressFamily != AddressFamily.InterNetwork))
        {
          continue;
        }

        var address = adapter.GetPhysicalAddress();
        macAddress.Add(address.ToString());
      }
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting MAC addresses.");
    }

    return macAddress;
  }

  private MachineUuid ReadMachineUuid()
  {
    try
    {
      return GetMachineUuid();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting the machine identifier.");
      return MachineUuid.None;
    }
  }

  protected record MemoryInfo(double UsedMemory, double TotalMemory);
  protected record StorageInfo(double UsedStorage, double TotalStorage);
}