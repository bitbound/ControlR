using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Services.DeviceManagement;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.AgentInstaller;

public interface IInstallerKeyUninstaller
{
  /// <summary>
  /// Commands the uninstall for every online device installed with the key, takes those rows offline,
  /// and tells viewers. A device the command fails to reach is left to the handshake guard.
  /// </summary>
  Task UninstallOnlineDevices(Guid keyId, Guid tenantId, CancellationToken cancellationToken);
}

public sealed class InstallerKeyUninstaller(
  IDbContextFactory<AppDb> dbContextFactory,
  IDeviceManager deviceManager,
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  IHubContext<ViewerHub, IViewerHubClient> viewerHub,
  IAgentVersionProvider agentVersionProvider,
  ILogger<InstallerKeyUninstaller> logger) : IInstallerKeyUninstaller
{
  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly IAgentVersionProvider _agentVersionProvider = agentVersionProvider;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly IDeviceManager _deviceManager = deviceManager;
  private readonly ILogger<InstallerKeyUninstaller> _logger = logger;
  private readonly IHubContext<ViewerHub, IViewerHubClient> _viewerHub = viewerHub;

  public async Task UninstallOnlineDevices(Guid keyId, Guid tenantId, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var devices = await db.Devices
      .IgnoreQueryFilters()
      .Where(x => x.AgentInstallerKeyId == keyId && x.TenantId == tenantId && x.IsOnline)
      .Select(x => new { x.Id, x.ConnectionId, x.LastSeen })
      .ToListAsync(cancellationToken);

    var markedOffline = new List<Guid>();

    foreach (var device in devices)
    {
      try
      {
        await _agentHub.Clients.Client(device.ConnectionId).UninstallAgent(InstallerKeyRevocationPolicy.RevocationMessage);

        var offline = await _deviceManager.MarkDeviceOffline(device.Id, device.ConnectionId, device.LastSeen, cancellationToken);
        if (offline.IsSuccess)
        {
          markedOffline.Add(device.Id);
        }
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(
          ex,
          "Failed to command the uninstall for device {DeviceId} under revoked installer key {KeyId}. " +
          "The handshake guard still refuses its next connect.",
          device.Id,
          keyId);
      }
    }

    if (markedOffline.Count == 0)
    {
      return;
    }

    IReadOnlyList<InternalDtos.DeviceResponseDto> updates;
    try
    {
      // One read for the whole sweep, so a large fleet costs one query instead of one per device.
      updates = await DeviceOfflineReader.ReadAll(db, _agentVersionProvider, markedOffline, cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _logger.LogWarning(
        ex,
        "Took the devices under revoked installer key {KeyId} offline but could not read their rows to tell viewers.",
        keyId);
      return;
    }

    foreach (var update in updates)
    {
      try
      {
        await _viewerHub.Clients.Group(HubGroupNames.DeviceHeartbeat(update.Id)).ReceiveDeviceUpdate(update);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(
          ex,
          "Took device {DeviceId} offline under revoked installer key {KeyId} but could not tell its viewers.",
          update.Id,
          keyId);
      }
    }
  }
}
