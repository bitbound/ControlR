using ControlR.Web.Server.Extensions.Dtos.Internal;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Builds the offline updates viewers receive from the stored rows, or skips a row that is gone or
/// has been taken back online since.
/// </summary>
internal static class DeviceOfflineReader
{
  internal static async Task<InternalDtos.DeviceResponseDto?> Read(
    AppDb db,
    IAgentVersionProvider agentVersionProvider,
    Guid deviceId,
    DateTimeOffset lastSeen,
    CancellationToken cancellationToken)
  {
    var device = await OfflineRows(db)
      .FirstOrDefaultAsync(x => x.Id == deviceId, cancellationToken);

    return device is null ? null : await ToOfflineDto(device, lastSeen, agentVersionProvider, cancellationToken);
  }

  internal static async Task<IReadOnlyList<InternalDtos.DeviceResponseDto>> ReadAll(
    AppDb db,
    IAgentVersionProvider agentVersionProvider,
    IReadOnlyCollection<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    var devices = await OfflineRows(db)
      .Where(x => deviceIds.Contains(x.Id))
      .ToListAsync(cancellationToken);

    var dtos = new List<InternalDtos.DeviceResponseDto>(devices.Count);
    foreach (var device in devices)
    {
      dtos.Add(await ToOfflineDto(device, device.LastSeen, agentVersionProvider, cancellationToken));
    }

    return dtos;
  }

  // A handshake or a heartbeat drain may have taken a row back online since its offline write, and
  // that path already broadcast online. Pushing offline for it here would contradict that.
  private static IQueryable<Device> OfflineRows(AppDb db) =>
    db.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Tags)
      .Where(x => !x.IsOnline);

  private static async Task<InternalDtos.DeviceResponseDto> ToOfflineDto(
    Device device,
    DateTimeOffset lastSeen,
    IAgentVersionProvider agentVersionProvider,
    CancellationToken cancellationToken)
  {
    var isOutdated = await agentVersionProvider.IsAgentOutdated(device.AgentVersion, cancellationToken);

    return device.ToInternalResponseDto(isOutdated) with
    {
      IsOnline = false,
      ConnectionId = string.Empty,
      LastSeen = lastSeen
    };
  }
}
