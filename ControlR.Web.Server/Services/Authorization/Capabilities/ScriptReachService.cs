using Microsoft.AspNetCore.Mvc;

using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Constants;
namespace ControlR.Web.Server.Services.Authorization.Capabilities;

/// <summary>
/// The mutation-time gate for script-execution reach. A change that widens what a schedule can run
/// must leave the caller holding <see cref="PermissionNames.DeviceScriptExecute"/> over every device
/// it newly exposes. The dispatch-time check in the schedule runner is the backstop behind this.
/// </summary>
public interface IScriptReachService
{
  /// <summary>
  /// Returns <c>null</c> when the actor may run scripts on every device, or the problem to answer
  /// with when the change would expose a device the actor cannot run scripts on.
  /// </summary>
  Task<IActionResult?> RequireReach(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken);
}

public sealed class ScriptReachService(
  AppDb appDb,
  IResourceDescriptorFactory resourceFactory,
  IPermissionEvaluator permissionEvaluator) : IScriptReachService
{
  private readonly AppDb _appDb = appDb;
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;

  public async Task<IActionResult?> RequireReach(
    PrincipalDescriptor actor,
    Guid tenantId,
    IReadOnlyList<Guid> deviceIds,
    CancellationToken cancellationToken)
  {
    var unreachable = await GetUnreachableDevices(actor, tenantId, deviceIds, cancellationToken);
    if (unreachable.Count == 0)
    {
      return null;
    }

    return new ObjectResult(new ProblemDetails
    {
      Status = StatusCodes.Status403Forbidden,
      Title = V1ProblemTitles.Forbidden,
      Detail = $"This change would expose {unreachable.Count} device(s) to a script schedule, and you do not have permission to run scripts on them.",
    })
    {
      StatusCode = StatusCodes.Status403Forbidden,
      ContentTypes = { "application/problem+json" },
    };
  }

  private async Task<IReadOnlyList<Guid>> GetUnreachableDevices(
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
      .Where(x => x.TenantId == tenantId && deviceIds.Contains(x.Id))
      .ToListAsync(cancellationToken);

    var requests = new List<PermissionEvaluationRequest>(devices.Count);
    var deviceIdsByRequest = new Dictionary<PermissionEvaluationRequest, Guid>(devices.Count);
    foreach (var device in devices)
    {
      var resource = await _resourceFactory.CreateDevice(device, cancellationToken);
      var request = new PermissionEvaluationRequest(PermissionNames.DeviceScriptExecute, resource);
      requests.Add(request);
      deviceIdsByRequest[request] = device.Id;
    }

    var results = await _permissionEvaluator.EvaluateBatch(actor, requests, cancellationToken);

    var unreachable = requests
      .Where(request => !results[request].Allowed)
      .Select(request => deviceIdsByRequest[request])
      .ToList();

    // An id that resolves to no device in this tenant cannot be authorized, so it counts as unreachable.
    var resolved = devices.Select(x => x.Id).ToHashSet();
    unreachable.AddRange(deviceIds.Where(id => !resolved.Contains(id)));

    return unreachable;
  }
}
