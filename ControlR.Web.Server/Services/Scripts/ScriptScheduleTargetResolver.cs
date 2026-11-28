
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
    bool requireAllTargetKinds,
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
    bool requireAllTargetKinds,
    CancellationToken cancellationToken)
  {
    var deviceIds = IdsFor(targets, ScriptScheduleTargetKind.Device, x => x.DeviceId);
    var groupIds = IdsFor(targets, ScriptScheduleTargetKind.DeviceGroup, x => x.DeviceGroupId);
    var tagIds = IdsFor(targets, ScriptScheduleTargetKind.Tag, x => x.TagId);
    var customerIds = IdsFor(targets, ScriptScheduleTargetKind.Customer, x => x.CustomerId);

    // One set per kind that was named. Membership rows carry no tenant of their own, so each kind
    // reaches its tenant by its own predicate rather than relying on the existence check at the end.
    var kinds = new List<HashSet<Guid>>();

    if (deviceIds.Count > 0)
    {
      kinds.Add([.. deviceIds]);
    }

    if (groupIds.Count > 0)
    {
      var members = await appDb.DeviceGroupMembers
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => groupIds.Contains(x.DeviceGroupId) && x.DeviceGroup!.TenantId == tenantId)
        .Select(x => x.DeviceId)
        .ToListAsync(cancellationToken);

      kinds.Add([.. members]);
    }

    if (tagIds.Count > 0)
    {
      var tagged = await appDb.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.TenantId == tenantId && x.Tags!.Any(t => tagIds.Contains(t.Id)))
        .Select(x => x.Id)
        .ToListAsync(cancellationToken);

      kinds.Add([.. tagged]);
    }

    if (customerIds.Count > 0)
    {
      var owned = await appDb.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.TenantId == tenantId && x.CustomerId != null && customerIds.Contains(x.CustomerId.Value))
        .Select(x => x.Id)
        .ToListAsync(cancellationToken);

      kinds.Add([.. owned]);
    }

    if (kinds.Count == 0)
    {
      return [];
    }

    var matched = kinds[0];

    foreach (var kind in kinds.Skip(1))
    {
      if (requireAllTargetKinds)
      {
        matched.IntersectWith(kind);
      }
      else
      {
        matched.UnionWith(kind);
      }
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
    // how many schedules the tenant has. A kind the schedule never named imposes no condition.
    return await appDb.ScriptSchedules
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Targets)
      .Where(x => x.TenantId == tenantId && x.Targets.Any())
      .Where(x => x.RequireAllTargetKinds
        ? (!x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Device) ||
            x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Device && t.DeviceId == deviceId)) &&
          (!x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.DeviceGroup) ||
            x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.DeviceGroup &&
              t.DeviceGroupId != null && groupIds.Contains(t.DeviceGroupId.Value))) &&
          (!x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Tag) ||
            x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Tag &&
              t.TagId != null && tagIds.Contains(t.TagId.Value))) &&
          (!x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Customer) ||
            x.Targets.Any(t => t.Kind == ScriptScheduleTargetKind.Customer &&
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

  private static List<Guid> IdsFor(
    IReadOnlyList<ScriptScheduleTarget> targets,
    ScriptScheduleTargetKind kind,
    Func<ScriptScheduleTarget, Guid?> selector)
  {
    return [.. targets.Where(x => x.Kind == kind).Select(selector).OfType<Guid>()];
  }
}
