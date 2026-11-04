using System.Security.Claims;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Web.Server.Services.DeviceFileSystem;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Services.Pwsh;

/// <summary>
/// Runs one PowerShell command on a connected agent over the hub and returns what it produced, under
/// the same guards as the device file system operations.
/// </summary>
/// <remarks>
/// The service never chooses a status code; that belongs to the caller.
/// <para>
/// The agent enforces the command timeout. The <c>expectedTenantId</c> overload matches the device
/// load to the caller's tenant, as the versioned API passes.
/// </para>
/// </remarks>
public interface IPwshExecutionService
{
  Task<FileSystemOutcome<PwshExecuteResponseDto>> Execute(
    ClaimsPrincipal user,
    Guid deviceId,
    string command,
    int timeoutSeconds,
    CancellationToken cancellationToken,
    Guid? expectedTenantId = null);
}

public class PwshExecutionService(
  AppDb appDb,
  IAuthorizationService authorizationService,
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  ILogger<PwshExecutionService> logger) : IPwshExecutionService
{
  private static readonly TimeSpan _cancelGrace = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan _transportGrace = TimeSpan.FromSeconds(15);

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly AppDb _appDb = appDb;
  private readonly IAuthorizationService _authorizationService = authorizationService;
  private readonly ILogger<PwshExecutionService> _logger = logger;

  public async Task<FileSystemOutcome<PwshExecuteResponseDto>> Execute(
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
      return new(FileSystemFailure.DeviceNotFound, null, null);
    }

    var authResult = await _authorizationService.AuthorizeAsync(user, device, DeviceResourcePolicies.TerminalUse);

    if (!authResult.Succeeded)
    {
      _logger.LogCritical(
        "Authorization failed for user {UserName} on device {DeviceId}.",
        user.Identity?.Name,
        deviceId);
      return new(FileSystemFailure.Forbidden, null, null);
    }

    // The connection id is checked alongside the online flag because the hub call below addresses it,
    // and SignalR's Clients.Client("") is a no-op that never returns a result.
    if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
    {
      _logger.LogWarning("Device {DeviceId} is not online.", deviceId);
      return new(FileSystemFailure.DeviceOffline, null, null);
    }

    var executionId = Guid.NewGuid();
    var request = new PwshExecuteRequestDto(command, timeoutSeconds, executionId);

    try
    {
      // The agent enforces the command timeout itself. This bound only covers the transport, so a
      // wedged agent cannot hold the request open past the command's own deadline plus grace.
      using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      linkedCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds) + _transportGrace);

      var result = await _agentHub
        .Clients
        .Client(device.ConnectionId)
        .ExecutePwsh(request)
        .WaitAsync(linkedCts.Token);

      if (result is null)
      {
        _logger.LogWarning("No response received from agent for PowerShell execution on device {DeviceId}", deviceId);
        return new(FileSystemFailure.NoResponse, null, null);
      }

      if (!result.IsSuccess)
      {
        _logger.LogWarning("PowerShell execution failed on device {DeviceId}: {Reason}", deviceId, result.Reason);
        return new(FileSystemFailure.RemoteFailure, result.Reason, null) { Code = result.FailureCode };
      }

      return new(FileSystemFailure.None, null, result.Value);
    }
    catch (OperationCanceledException)
    {
      _logger.LogWarning("PowerShell execution on device {DeviceId} was canceled or timed out.", deviceId);
      await TryCancelAgent(device.ConnectionId, executionId);
      return new(FileSystemFailure.Cancelled, null, null);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error executing PowerShell command on device {DeviceId}", deviceId);
      return new(FileSystemFailure.Unexpected, ex.Message, null);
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
