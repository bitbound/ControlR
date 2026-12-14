using System.Net;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Constants;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.DeviceManagement;

namespace ControlR.Web.Server.Services.AgentInstaller;

public interface IAgentEnrollmentCoordinator
{
  /// <summary>
  /// Consumes the installer key and writes the device in one transaction on one context, under the
  /// key's lock, so a committed usage row always has its device row beside it.
  /// </summary>
  Task<HttpResult<Device>> Enroll(
    Guid installerKeyId,
    string installerKeySecret,
    DeviceUpdateRequestDto deviceDto,
    IReadOnlyList<Guid>? tagIds,
    string? publicKeyBase64,
    Guid? customerId,
    IPAddress? remoteIpAddress,
    CancellationToken cancellationToken);
}

public class AgentEnrollmentCoordinator(
  IAsyncLock asyncLock,
  IAppDbSession appDbSession,
  IAgentInstallerKeyManager keyManager,
  IDeviceManager deviceManager,
  TimeProvider timeProvider,
  ILogger<AgentEnrollmentCoordinator> logger) : IAgentEnrollmentCoordinator
{
  private readonly IAppDbSession _appDbSession = appDbSession;
  private readonly IAsyncLock _asyncLock = asyncLock;
  private readonly IDeviceManager _deviceManager = deviceManager;
  private readonly IAgentInstallerKeyManager _keyManager = keyManager;
  private readonly ILogger<AgentEnrollmentCoordinator> _logger = logger;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task<HttpResult<Device>> Enroll(
    Guid installerKeyId,
    string installerKeySecret,
    DeviceUpdateRequestDto deviceDto,
    IReadOnlyList<Guid>? tagIds,
    string? publicKeyBase64,
    Guid? customerId,
    IPAddress? remoteIpAddress,
    CancellationToken cancellationToken)
  {
    // The lock covers the commit, so a delete or a second consumer of the last allowed use cannot
    // land between the key's usage row and the device row that references it.
    await using var lockHandle = await _asyncLock.Acquire(LockKeys.GetInstallerKey(installerKeyId), cancellationToken);

    var db = _appDbSession.Db;
    var connectionContext = new DeviceConnectionContext(
      ConnectionId: string.Empty,
      RemoteIpAddress: remoteIpAddress,
      LastSeen: _timeProvider.GetUtcNow(),
      IsOnline: false);

    Device device;

    try
    {
      await using var transaction = await db.BeginTransactionIfRelational(cancellationToken);

      var keyResult = await _keyManager.ValidateKey(db, installerKeyId, installerKeySecret, cancellationToken);
      if (!keyResult.IsSuccess)
      {
        return HttpResult.Fail<Device>(keyResult.ErrorCode, keyResult.Reason);
      }

      // The device row is written before the usage row so the usage can record what the device was
      // called, which is what identifies it once the device is deleted.
      device = await _deviceManager.AddOrUpdateOnContext(
        db,
        deviceDto,
        connectionContext,
        tagIds,
        publicKeyBase64,
        customerId,
        installerKeyId: keyResult.Value.Id,
        cancellationToken);

      var consumeResult = await _keyManager.ConsumeKey(
        db,
        keyResult.Value,
        device.Id,
        device.Name,
        device.Alias,
        remoteIpAddress?.ToString(),
        cancellationToken);

      if (!consumeResult.IsSuccess)
      {
        return HttpResult.Fail<Device>(consumeResult.ErrorCode, consumeResult.Reason);
      }

      if (transaction is not null)
      {
        await transaction.CommitAsync(cancellationToken);
      }
    }
    catch (DbUpdateException ex) when (ex.IsForeignKeyViolation())
    {
      // A delete that did not wait for this lock removed the key first. The enrollment is refused
      // rather than half-written, and the agent retries with a key that still exists.
      _logger.LogWarning(ex, "Device {DeviceId} could not enroll because installer key {KeyId} is gone.", deviceDto.Id, installerKeyId);
      return HttpResult.Fail<Device>(
        HttpResultErrorCode.Conflict,
        "The installer key was deleted while the device was enrolling. Try again with a current key.");
    }

    await _deviceManager.PublishConnectionState(db, device, connectionContext);

    return HttpResult.Ok(device);
  }
}
