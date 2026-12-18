
using ControlR.Libraries.Api.Contracts.FilterSort;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Turns a schedule's targets into the devices it should reach.
/// </summary>
public interface IScriptScheduleTargetResolver
{
  Task<List<Guid>> ResolveDeviceIds(
    AppDb appDb,
    Guid tenantId,
    IReadOnlyList<ScriptScheduleTarget> targets,
    FilterMatchMode targetFilterMatchMode,
    CancellationToken cancellationToken);

  /// <summary>
  /// The devices that a schedule would start reaching once they gain the group, customer, or tag named by
  /// <paramref name="kind"/> and <paramref name="id"/>. A device a schedule already reaches is left out.
  /// </summary>
  Task<List<Guid>> ResolveNewlyReachedDeviceIds(
    AppDb appDb,
    Guid tenantId,
    ScriptScheduleTargetKind kind,
    Guid id,
    IReadOnlyList<Guid> deviceIds,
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
    Guid tenantId,
    IReadOnlyList<ScriptScheduleTarget> targets,
    FilterMatchMode targetFilterMatchMode,
    CancellationToken cancellationToken)
  {
    // A picked device is a member of the set, not a condition on it, so several device targets add up
    // even under All. Every other target is a condition, and the match mode applies between them.
    HashSet<Guid>? matched = null;

    var pickedDevices = targets
      .Where(x => x.Kind == ScriptScheduleTargetKind.Device)
      .Select(x => x.DeviceId)
      .OfType<Guid>()
      .ToHashSet();

    if (pickedDevices.Count > 0)
    {
      matched = pickedDevices;
    }

    foreach (var target in targets.Where(x => x.Kind != ScriptScheduleTargetKind.Device))
    {
      var devices = await ResolveTarget(appDb, tenantId, target, cancellationToken);

      if (matched is null)
      {
        matched = devices;
      }
      else if (targetFilterMatchMode == FilterMatchMode.All)
      {
        matched.IntersectWith(devices);
      }
      else
      {
        matched.UnionWith(devices);
      }
    }

    if (matched is null)
    {
      return [];
    }

    // A target naming a row the tenant no longer has contributes nothing rather than failing the run.
    // Devices are ordered so a rerun dispatches in a predictable sequence.
    return await appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.TenantId == tenantId && matched.Contains(x.Id))
      .OrderBy(x => x.Name)
      .Select(x => x.Id)
      .ToListAsync(cancellationToken);
  }

  /// <inheritdoc/>
  public async Task<List<Guid>> ResolveNewlyReachedDeviceIds(
    AppDb appDb,
    Guid tenantId,
    ScriptScheduleTargetKind kind,
    Guid id,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    if (deviceIds.Count == 0)
    {
      return [];
    }

    // A target row sets only the column its kind names, so the id alone finds every schedule this change could reach.
    var schedules = await appDb.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == tenantId)
      .Where(x => x.Targets.Any(target => target.DeviceGroupId == id || target.CustomerId == id || target.TagId == id))
      .ToListAsync(cancellationToken);

    if (schedules.Count == 0)
    {
      return [];
    }

    var devices = await appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.TenantId == tenantId && deviceIds.Contains(x.Id))
      .Select(x => new
      {
        x.Id,
        x.CustomerId,
        DeviceGroupIds = x.DeviceGroupMembers!.Select(member => member.DeviceGroupId).ToList(),
        TagIds = x.Tags!.Select(tag => tag.Id).ToList()
      })
      .ToListAsync(cancellationToken);

    var newlyReached = new List<Guid>();

    foreach (var device in devices)
    {
      var before = new DeviceTargetState(device.Id, device.CustomerId, device.DeviceGroupIds, device.TagIds);
      var after = kind switch
      {
        ScriptScheduleTargetKind.DeviceGroup => before with { DeviceGroupIds = [.. before.DeviceGroupIds, id] },
        ScriptScheduleTargetKind.Tag => before with { TagIds = [.. before.TagIds, id] },
        ScriptScheduleTargetKind.Customer => before with { CustomerId = id },
        _ => before
      };

      if (schedules.Any(schedule => !Reaches(schedule, before) && Reaches(schedule, after)))
      {
        newlyReached.Add(device.Id);
      }
    }

    return newlyReached;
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

    var device = await appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Where(x => x.Id == deviceId)
      .Select(x => new { x.CustomerId, TagIds = x.Tags!.Select(tag => tag.Id).ToList() })
      .FirstOrDefaultAsync(cancellationToken);

    if (device is null)
    {
      return [];
    }

    var tagIds = device.TagIds;
    var customerId = device.CustomerId;

    // The device's own memberships are read once, so the schedule query stays one round trip no matter
    // how many schedules the tenant has. A picked device must be one of the schedule's device targets,
    // and every other target must match.
    return await appDb.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == tenantId && x.Targets.Any())
      .Where(x => x.TargetFilterMatchMode == FilterMatchMode.All
        ? (!x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Device) ||
            x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Device && t.DeviceId == deviceId)) &&
          x.Targets.All(t =>
            t.Kind == ScriptScheduleTargetKind.Device ||
            (t.Kind == ScriptScheduleTargetKind.DeviceGroup &&
              t.DeviceGroupId != null && groupIds.Contains(t.DeviceGroupId.Value)) ||
            (t.Kind == ScriptScheduleTargetKind.Tag &&
              t.TagId != null && tagIds.Contains(t.TagId.Value)) ||
            (t.Kind == ScriptScheduleTargetKind.Customer &&
              t.CustomerId != null && customerId != null && t.CustomerId == customerId))
        : x.Targets.Any(t =>
            (t.Kind == ScriptScheduleTargetKind.Device && t.DeviceId == deviceId) ||
            (t.Kind == ScriptScheduleTargetKind.DeviceGroup &&
              t.DeviceGroupId != null && groupIds.Contains(t.DeviceGroupId.Value)) ||
            (t.Kind == ScriptScheduleTargetKind.Tag &&
              t.TagId != null && tagIds.Contains(t.TagId.Value)) ||
            (t.Kind == ScriptScheduleTargetKind.Customer &&
              t.CustomerId != null && customerId != null && t.CustomerId == customerId)))
      .ToListAsync(cancellationToken);
  }

  private static bool Matches(ScriptScheduleTarget target, DeviceTargetState device) => target.Kind switch
  {
    ScriptScheduleTargetKind.DeviceGroup => target.DeviceGroupId is { } groupId && device.DeviceGroupIds.Contains(groupId),
    ScriptScheduleTargetKind.Tag => target.TagId is { } tagId && device.TagIds.Contains(tagId),
    ScriptScheduleTargetKind.Customer => target.CustomerId is { } customerId && device.CustomerId == customerId,
    _ => false
  };

  /// <summary>
  /// Mirrors the predicate in ResolveSchedulesForDevice for a device whose memberships are not saved yet.
  /// A picked device joins the set, and every other target is a condition on it.
  /// </summary>
  private static bool Reaches(ScriptSchedule schedule, DeviceTargetState device)
  {
    var deviceTargets = schedule.Targets.Where(x => x.Kind == ScriptScheduleTargetKind.Device).ToList();
    var conditions = schedule.Targets.Where(x => x.Kind != ScriptScheduleTargetKind.Device).ToList();
    var isPicked = deviceTargets.Any(x => x.DeviceId == device.Id);

    if (schedule.TargetFilterMatchMode == FilterMatchMode.All)
    {
      return (deviceTargets.Count == 0 || isPicked) && conditions.All(x => Matches(x, device));
    }

    return isPicked || conditions.Any(x => Matches(x, device));
  }

  private static async Task<HashSet<Guid>> ResolveTarget(
    AppDb appDb,
    Guid tenantId,
    ScriptScheduleTarget target,
    CancellationToken cancellationToken)
  {
    if (target.Kind == ScriptScheduleTargetKind.DeviceGroup)
    {
      if (target.DeviceGroupId is not { } groupId)
      {
        return [];
      }

      // Membership rows carry no tenant of their own, so the group carries it instead.
      return [.. await appDb.DeviceGroupMembers
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.DeviceGroupId == groupId && x.DeviceGroup!.TenantId == tenantId)
        .Select(x => x.DeviceId)
        .ToListAsync(cancellationToken)];
    }

    if (target.Kind == ScriptScheduleTargetKind.Tag)
    {
      if (target.TagId is not { } tagId)
      {
        return [];
      }

      return [.. await appDb.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.TenantId == tenantId && x.Tags!.Any(t => t.Id == tagId))
        .Select(x => x.Id)
        .ToListAsync(cancellationToken)];
    }

    if (target.Kind == ScriptScheduleTargetKind.Customer)
    {
      if (target.CustomerId is not { } customerId)
      {
        return [];
      }

      return [.. await appDb.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.TenantId == tenantId && x.CustomerId == customerId)
        .Select(x => x.Id)
        .ToListAsync(cancellationToken)];
    }

    return [];
  }

  private sealed record DeviceTargetState(
    Guid Id,
    Guid? CustomerId,
    List<Guid> DeviceGroupIds,
    List<Guid> TagIds);
}
