
namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Turns a schedule's targets into the devices it should reach.
/// </summary>
public interface IScriptScheduleTargetResolver
{
  Task<List<Guid>> ResolveDeviceIds(
    AppDb appDb,
    ScriptSchedule schedule,
    CancellationToken cancellationToken);

  /// <summary>
  /// The tenant's schedules whose targets reach one device, which is the inverse of
  /// <see cref="ResolveDeviceIds"/>. A reconnect asks this instead of expanding every schedule.
  /// </summary>
  Task<List<ScriptSchedule>> ResolveSchedulesForDevice(
    AppDb appDb,
    Guid tenantId,
    Guid deviceId,
    CancellationToken cancellationToken);
}

/// <inheritdoc cref="IScriptScheduleTargetResolver"/>
public sealed class ScriptScheduleTargetResolver : IScriptScheduleTargetResolver
{
  /// <inheritdoc/>
  public async Task<List<Guid>> ResolveDeviceIds(
    AppDb appDb,
    ScriptSchedule schedule,
    CancellationToken cancellationToken)
  {
    var deviceIds = new HashSet<Guid>();
    var groupIds = new List<Guid>();
    var tagIds = new List<Guid>();

    foreach (var target in schedule.Targets ?? [])
    {
      switch (target.Kind)
      {
        case ScriptScheduleTargetKind.Device when target.DeviceId is { } deviceId:
          deviceIds.Add(deviceId);
          break;

        case ScriptScheduleTargetKind.DeviceGroup when target.DeviceGroupId is { } groupId:
          groupIds.Add(groupId);
          break;

        case ScriptScheduleTargetKind.Tag when target.TagId is { } tagId:
          tagIds.Add(tagId);
          break;
      }
    }

    // One query per kind rather than one per target, so a schedule that names many groups or tags does
    // not pay a round trip for each. Membership rows carry no tenant of their own, so each kind has to
    // reach its tenant by its own predicate instead of relying on the existence check below.
    if (groupIds.Count > 0)
    {
      var groupMembers = await appDb.DeviceGroupMembers
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => groupIds.Contains(x.DeviceGroupId) && x.DeviceGroup!.TenantId == schedule.TenantId)
        .Select(x => x.DeviceId)
        .ToListAsync(cancellationToken);

      foreach (var deviceId in groupMembers)
      {
        deviceIds.Add(deviceId);
      }
    }

    if (tagIds.Count > 0)
    {
      var tagged = await appDb.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.TenantId == schedule.TenantId && x.Tags!.Any(t => tagIds.Contains(t.Id)))
        .Select(x => x.Id)
        .ToListAsync(cancellationToken);

      foreach (var deviceId in tagged)
      {
        deviceIds.Add(deviceId);
      }
    }

    // A target that names a row the tenant no longer has contributes nothing rather than failing the
    // whole run. Devices are ordered so a rerun dispatches in a predictable sequence.
    var existing = await appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.TenantId == schedule.TenantId && deviceIds.Contains(x.Id))
      .OrderBy(x => x.Name)
      .Select(x => x.Id)
      .ToListAsync(cancellationToken);

    return existing;
  }

  /// <inheritdoc/>
  public async Task<List<ScriptSchedule>> ResolveSchedulesForDevice(
    AppDb appDb,
    Guid tenantId,
    Guid deviceId,
    CancellationToken cancellationToken)
  {
    var groupIds = await appDb.DeviceGroupMembers
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.DeviceId == deviceId)
      .Select(x => x.DeviceGroupId)
      .ToListAsync(cancellationToken);

    var tagIds = await appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == deviceId)
      .SelectMany(x => x.Tags!.Select(tag => tag.Id))
      .ToListAsync(cancellationToken);

    // The device's own memberships are read once, so the schedule query stays one round trip no matter
    // how many schedules the tenant has.
    return await appDb.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == tenantId)
      .Where(x => x.Targets.Any(target =>
        (target.Kind == ScriptScheduleTargetKind.Device && target.DeviceId == deviceId) ||
        (target.Kind == ScriptScheduleTargetKind.DeviceGroup &&
          target.DeviceGroupId != null && groupIds.Contains(target.DeviceGroupId.Value)) ||
        (target.Kind == ScriptScheduleTargetKind.Tag &&
          target.TagId != null && tagIds.Contains(target.TagId.Value))))
      .ToListAsync(cancellationToken);
  }
}
