using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.Scripts;
namespace ControlR.Web.Server.Services.Authorization.Capabilities;

/// <summary>
/// The mutation-time gate for script-execution reach, with the schedule runner's dispatch-time check
/// behind it. A change that would make a schedule reach a device must leave the caller holding
/// <see cref="PermissionNames.DeviceScriptExecute"/> over that device. Nothing is gated while scripting is off.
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
  /// <see cref="HttpResultErrorCode.ScriptReachDenied"/> when one is out of reach.
  /// </summary>
  Task<HttpResult> RequireReach(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken);

  /// <summary>
  /// The same verdict over the devices that would newly fall to a schedule because they gain
  /// <paramref name="exposure"/>. A device no schedule would reach is not checked.
  /// </summary>
  Task<HttpResult> RequireReachForExposure(
    PrincipalDescriptor actor,
    Guid tenantId,
    ScriptReachExposure exposure,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken);
}

public sealed class ScriptReachGate(
  AppDb appDb,
  IDeviceAuthorizer deviceAuthorizer,
  IScriptScheduleTargetResolver targetResolver,
  IOptionsMonitor<ExperimentalFeatures> experimentalFeatures) : IScriptReachGate
{
  private readonly AppDb _appDb = appDb;
  private readonly IDeviceAuthorizer _deviceAuthorizer = deviceAuthorizer;
  private readonly IOptionsMonitor<ExperimentalFeatures> _experimentalFeatures = experimentalFeatures;
  private readonly IScriptScheduleTargetResolver _targetResolver = targetResolver;

  // With scripting off its permission is hidden from the assignable catalog, so the gate could never be met.
  private bool IsScriptingEnabled => _experimentalFeatures.CurrentValue.EnableScripting;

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
    if (!IsScriptingEnabled)
    {
      return HttpResult.Ok();
    }

    var unreachable = await GetUnreachableDevices(actor, tenantId, deviceIds, cancellationToken);
    return unreachable.Count == 0
      ? HttpResult.Ok()
      : HttpResult.Fail(
        HttpResultErrorCode.ScriptReachDenied,
        "You do not have permission to run scripts on every device this change affects.");
  }

  public async Task<HttpResult> RequireReachForExposure(
    PrincipalDescriptor actor,
    Guid tenantId,
    ScriptReachExposure exposure,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    if (!IsScriptingEnabled)
    {
      return HttpResult.Ok();
    }

    var newlyReached = await _targetResolver.ResolveNewlyReachedDeviceIds(
      _appDb, tenantId, exposure.Kind, exposure.Id, deviceIds, cancellationToken);
    var unreachable = await GetUnreachableDevices(actor, tenantId, newlyReached, cancellationToken);
    return unreachable.Count == 0
      ? HttpResult.Ok()
      : HttpResult.Fail(
        HttpResultErrorCode.ScriptReachDenied,
        "A script schedule would start running on a device you do not have permission to run scripts on.");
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
