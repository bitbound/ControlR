using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Primitives;
namespace ControlR.Web.Server.Services.Authorization.Capabilities;

/// <summary>
/// The mutation-time gate for script-execution reach. A change that widens what a schedule can run
/// must leave the caller holding <see cref="PermissionNames.DeviceScriptExecute"/> over every device
/// it newly exposes. The dispatch-time check in the schedule runner is the backstop behind this.
/// </summary>
public interface IScriptReachGate
{
  /// <summary>
  /// The devices in <paramref name="tenantId"/> that <paramref name="actor"/> may run scripts on.
  /// An id that matches no device in the tenant returns nothing.
  /// </summary>
  Task<IReadOnlyList<Device>> GetReachableDevices(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken);

  /// <summary>
  /// Returns a successful result when the actor may run scripts on every device, or a failure carrying
  /// <see cref="HttpResultErrorCode.ScriptReachDenied"/> when the change would expose a device the actor
  /// cannot run scripts on.
  /// </summary>
  Task<HttpResult> RequireReach(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken);
}

public sealed class ScriptReachGate(
  AppDb appDb,
  IDeviceAuthorizer deviceAuthorizer) : IScriptReachGate
{
  private readonly AppDb _appDb = appDb;
  private readonly IDeviceAuthorizer _deviceAuthorizer = deviceAuthorizer;

  public async Task<IReadOnlyList<Device>> GetReachableDevices(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    if (deviceIds.Count == 0)
    {
      return [];
    }

    var devices = await _appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      // The members spare the resource factory a fallback query per device. The customer names the preview.
      .Include(x => x.DeviceGroupMembers)
      .Include(x => x.Customer)
      .Where(x => x.TenantId == tenantId && deviceIds.Contains(x.Id))
      .ToListAsync(cancellationToken);

    var decisions = await _deviceAuthorizer.EvaluateScriptExecuteBatch(actor, devices, cancellationToken);

    return [.. devices.Where(x => decisions.TryGetValue(x.Id, out var decision) && decision.Allowed)];
  }

  public async Task<HttpResult> RequireReach(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    var unreachable = await GetUnreachableDevices(actor, tenantId, deviceIds, cancellationToken);
    return unreachable.Count == 0
      ? HttpResult.Ok()
      : HttpResult.Fail(
        HttpResultErrorCode.ScriptReachDenied,
        "You do not have permission to run scripts on every device this change affects.");
  }

  private async Task<IReadOnlyList<Guid>> GetUnreachableDevices(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    var reachable = await GetReachableDevices(actor, tenantId, deviceIds, cancellationToken);
    return [.. deviceIds.Except(reachable.Select(x => x.Id))];
  }
}
