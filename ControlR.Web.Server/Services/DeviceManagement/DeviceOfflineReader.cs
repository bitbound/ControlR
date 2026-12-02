using ControlR.Web.Server.Extensions.Dtos.Internal;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Builds the offline update viewers receive for a device from its stored row, or returns null when
/// the row is gone or has been taken back online since.
/// </summary>
internal static class DeviceOfflineReader
{
  internal static async Task<InternalDtos.DeviceResponseDto?> Read(
    AppDb db,
    IAgentVersionProvider agentVersionProvider,
    Guid deviceId,
    DateTimeOffset lastSeen)
  {
    var device = await db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Tags)
      .FirstOrDefaultAsync(x => x.Id == deviceId);

    if (device is null)
    {
      return null;
    }

    // A handshake or a heartbeat drain may have taken the row back online since the offline write,
    // and that path already broadcast online. Pushing offline here would contradict it.
    if (device.IsOnline)
    {
      return null;
    }

    var isOutdated = await agentVersionProvider.IsAgentOutdated(device.AgentVersion);

    return device.ToInternalResponseDto(isOutdated) with
    {
      IsOnline = false,
      ConnectionId = string.Empty,
      LastSeen = lastSeen
    };
  }
}
