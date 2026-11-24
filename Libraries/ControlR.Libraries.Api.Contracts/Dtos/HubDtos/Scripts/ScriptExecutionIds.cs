using System.Security.Cryptography;

namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

/// <summary>
/// Derives the execution id for a device's dispatch from the run and the device. A batched push carries
/// one uniform payload, so the id cannot travel per device; both the server and the agent compute the
/// same value here. It is stable for a run and device, so a redelivered dispatch keys the same job.
/// </summary>
public static class ScriptExecutionIds
{
  public static Guid For(Guid runId, Guid deviceId)
  {
    var bytes = new byte[32];
    runId.TryWriteBytes(bytes);
    deviceId.TryWriteBytes(bytes.AsSpan(16));
    var hash = SHA256.HashData(bytes);
    return new Guid(hash.AsSpan(0, 16));
  }
}