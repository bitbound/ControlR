using System.Security.Claims;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Services.DeviceManagement;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.Pwsh;

/// <summary>
/// Runs one PowerShell command on a connected agent over the hub and returns what it produced.
/// </summary>
public interface IDevicePwshDispatcher
{
  Task<DeviceOperationOutcome<PwshExecuteResponseDto>> Execute(
    ClaimsPrincipal user,
    Guid deviceId,
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken,
    Guid? expectedTenantId = null);

  /// <summary>
  /// Runs a command without consulting the authorization service. A background job holds no
  /// claims principal for the identity it acts on behalf of, so the caller has to evaluate the device
  /// script-execute permission itself and call this only for the devices that evaluation allowed.
  /// Calling it without that check dispatches arbitrary PowerShell with nothing behind it. The tenant
  /// is required rather than optional so a caller cannot skip the tenant predicate by forgetting it.
  /// </summary>
  Task<DeviceOperationOutcome<PwshExecuteResponseDto>> ExecuteWithoutAuthorization(
    Guid deviceId,
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken,
    Guid expectedTenantId);
}

public class DevicePwshDispatcher(
  AppDb appDb,
  IAuthorizationService authorizationService,
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  ILogger<DevicePwshDispatcher> logger) : IDevicePwshDispatcher
{
  private static readonly TimeSpan _cancelGrace = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan _transportGrace = TimeSpan.FromSeconds(15);

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly AppDb _appDb = appDb;
  private readonly IAuthorizationService _authorizationService = authorizationService;
  private readonly ILogger<DevicePwshDispatcher> _logger = logger;

  public async Task<DeviceOperationOutcome<PwshExecuteResponseDto>> Execute(
    ClaimsPrincipal user,
    Guid deviceId,
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken,
    Guid? expectedTenantId = null)
  {
    var device = await LoadDevice(deviceId, expectedTenantId, cancellationToken);

    if (device is null)
    {
      _logger.LogWarning("Device {DeviceId} not found.", deviceId);
      return new(DeviceOperationFailure.DeviceNotFound, null, null);
    }

    var authResult = await _authorizationService.AuthorizeAsync(user, device, DeviceResourcePolicies.ScriptExecute);

    if (!authResult.Succeeded)
    {
      _logger.LogCritical(
        "Authorization failed for user {UserName} on device {DeviceId}.",
        user.Identity?.Name,
        deviceId);
      return new(DeviceOperationFailure.Forbidden, null, null);
    }

    return await Dispatch(device, command, timeoutSeconds, cancellationToken);
  }

  public async Task<DeviceOperationOutcome<PwshExecuteResponseDto>> ExecuteWithoutAuthorization(
    Guid deviceId,
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken,
    Guid expectedTenantId)
  {
    var device = await LoadDevice(deviceId, expectedTenantId, cancellationToken);

    if (device is null)
    {
      _logger.LogWarning("Device {DeviceId} not found.", deviceId);
      return new(DeviceOperationFailure.DeviceNotFound, null, null);
    }

    return await Dispatch(device, command, timeoutSeconds, cancellationToken);
  }

  private async Task<DeviceOperationOutcome<PwshExecuteResponseDto>> Dispatch(
    Device device,
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken)
  {
    // Checked alongside IsOnline because Clients.Client("") is a no-op that never returns a result.
    if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
    {
      _logger.LogWarning("Device {DeviceId} is not online.", device.Id);
      return new(DeviceOperationFailure.DeviceOffline, null, null);
    }

    var executionId = Guid.NewGuid();
    var request = new PwshExecuteRequestDto(command, timeoutSeconds, executionId);

    try
    {
      // The agent enforces the command timeout. This bound covers only the transport.
      using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      linkedCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds) + _transportGrace);

      var result = await _agentHub
        .Clients
        .Client(device.ConnectionId)
        .ExecutePwsh(request)
        .WaitAsync(linkedCts.Token);

      if (result is null)
      {
        _logger.LogWarning(
          "No response received from agent for PowerShell execution on device {DeviceId}",
          device.Id);
        return new(DeviceOperationFailure.NoResponse, null, null);
      }

      if (!result.IsSuccess)
      {
        _logger.LogWarning(
          "PowerShell execution failed on device {DeviceId}: {Reason}",
          device.Id,
          result.Reason);
        return new(DeviceOperationFailure.RemoteFailure, result.Reason, null) { Code = result.FailureCode };
      }

      return new(DeviceOperationFailure.None, null, result.Value);
    }
    catch (OperationCanceledException)
    {
      _logger.LogWarning(
        "PowerShell execution on device {DeviceId} was canceled or timed out.",
        device.Id);
      await TryCancelAgent(device.ConnectionId, executionId);
      return new(DeviceOperationFailure.Cancelled, null, null);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error executing PowerShell command on device {DeviceId}", device.Id);
      return new(DeviceOperationFailure.Unexpected, ex.Message, null);
    }
  }

  private async Task<Device?> LoadDevice(
    Guid deviceId,
    Guid? expectedTenantId,
    CancellationToken cancellationToken)
  {
    var query = _appDb.Devices
      .AsNoTracking()
      .Where(x => x.Id == deviceId);

    if (expectedTenantId is Guid tenantId)
    {
      query = query.Where(x => x.TenantId == tenantId);
    }

    return await query.FirstOrDefaultAsync(cancellationToken);
  }

  /// <summary>
  /// Tells the agent to stop a command the caller has stopped waiting on, so an abandoned request does
  /// not leave the command running on the device until its own deadline. Best effort, since the caller
  /// already has its response.
  /// </summary>
  private async Task TryCancelAgent(string connectionId, Guid executionId)
  {
    try
    {
      using var cts = new CancellationTokenSource(_cancelGrace);
      await _agentHub
        .Clients
        .Client(connectionId)
        .CancelPwsh(new PwshCancelRequestDto(executionId))
        .WaitAsync(cts.Token);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Unable to cancel PowerShell execution {ExecutionId} on the agent.", executionId);
    }
  }
}
