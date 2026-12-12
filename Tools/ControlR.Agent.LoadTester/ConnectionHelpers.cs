using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Shared.Extensions;
using ControlR.Libraries.Shared.Helpers;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Services.Encryption;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlR.Agent.LoadTester;

public static class ConnectionHelper
{
  public static void ConfigureHubConnection(HttpConnectionOptions httpConnectionOptions)
  {
    ArgumentNullException.ThrowIfNull(httpConnectionOptions.Url);
    httpConnectionOptions.SkipNegotiation = true;
    httpConnectionOptions.Transports = HttpTransportType.WebSockets;
  }

  public static Task<DeviceUpdateRequestDto> CreateDevice(
    Guid deviceId,
    Guid tenantId,
    int deviceNumber,
    Version agentVersion)
  {
    var totalMemory = Random.Shared.Next(4, 128);
    var usedMemory = Math.Clamp(totalMemory * Random.Shared.NextDouble(), 2, totalMemory - .25);
    var totalStorage = Random.Shared.Next(64, 4_000);
    var usedStorage = Math.Clamp(totalStorage * Random.Shared.NextDouble(), 30, totalStorage - .5);
    var cpuUtilization = Random.Shared.NextDouble();
    var currentUser = RandomGenerator.GenerateString(8);
    var osDrive = new Drive()
    {
      DriveFormat = "NTFS",
      DriveType = DriveType.Fixed,
      Name = "C:\\",
      TotalSize = totalStorage * 1_073_741_824, // Convert GB to bytes
      FreeSpace = totalStorage * 1_073_741_824 - usedStorage * 1_073_741_824, // Convert GB to bytes,
      RootDirectory = "C:\\",
      VolumeLabel = "OS",
    };

    var device = new DeviceUpdateRequestDto(
      Id: deviceId,
      TenantId: tenantId,
      Name: $"Test Device {deviceNumber}",
      AgentVersion: $"{agentVersion}",
      Is64Bit: Environment.Is64BitOperatingSystem,
      OsArchitecture: RuntimeInformation.OSArchitecture,
      OsDescription: RuntimeInformation.OSDescription,
      Platform: SystemEnvironment.Instance.Platform,
      ProcessorCount: Environment.ProcessorCount,
      CpuUtilization: cpuUtilization,
      TotalMemory: totalMemory,
      TotalStorage: totalStorage,
      UsedMemory: usedMemory,
      UsedStorage: usedStorage,
      CurrentUsers: [currentUser],
      MacAddresses: [],
      LocalIpV4: IPAddress.Loopback.ToString(),
      LocalIpV6: "",
      Drives: [osDrive]
    );

    return device.AsTaskResult();
  }

  /// <summary>
  /// Signs a simulated agent's device update with a key derived from its index. The key must
  /// be stable across runs so an already-enrolled device can still pass signature checks.
  /// </summary>
  public static SignedDto<DeviceUpdateRequestDto> CreateSignedDeviceUpdate(
    DeviceUpdateRequestDto deviceDto,
    int deviceNumber)
  {
    var keyProvider = new Ed25519KeyProvider(TimeProvider.System, NullLogger<Ed25519KeyProvider>.Instance);

    var privateKey = SHA256.HashData(Encoding.UTF8.GetBytes($"ControlR.Agent.LoadTester.{deviceNumber}"));
    var publicKeyBase64 = Convert.ToBase64String(keyProvider.DerivePublicKey(privateKey));

    return keyProvider.Sign(deviceDto, privateKey, publicKeyBase64);
  }
}