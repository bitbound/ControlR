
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

    foreach (var target in schedule.Targets ?? [])
    {
      switch (target.Kind)
      {
        case ScriptScheduleTargetKind.Device when target.DeviceId is { } deviceId:
          deviceIds.Add(deviceId);
          break;

        case ScriptScheduleTargetKind.DeviceGroup when target.DeviceGroupId is { } groupId:
          var groupMembers = await appDb.DeviceGroupMembers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.DeviceGroupId == groupId)
            .Select(x => x.DeviceId)
            .ToListAsync(cancellationToken);

          foreach (var deviceId in groupMembers)
          {
            deviceIds.Add(deviceId);
          }
          break;

        case ScriptScheduleTargetKind.Tag when target.TagId is { } tagId:
          var tagged = await appDb.Devices
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.TenantId == schedule.TenantId && x.Tags!.Any(t => t.Id == tagId))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

          foreach (var deviceId in tagged)
          {
            deviceIds.Add(deviceId);
          }
          break;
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
}
