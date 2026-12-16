using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.PwshCommandCompletions;
using ControlR.Libraries.Shared.Helpers;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using ControlR.Libraries.WebSocketRelay.Client;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.WebUtilities;
using ControlR.Web.Server.Services.Settings;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.Authorization;
using System.Diagnostics;
using System.Security.Claims;
using ControlR.Web.Server.Services.Authorization.Capabilities;

namespace ControlR.Web.Server.Hubs;

[Authorize]
public partial class ViewerHub(
  TimeProvider timeProvider,
  UserManager<AppUser> userManager,
  AppDb appDb,
  IAuthorizationService authorizationService,
  IPermissionEvaluator permissionEvaluator,
  IResourceDescriptorFactory resourceFactory,
  IHubContext<AgentHub, IAgentHubClient> agentHub,
  IEffectiveUserPreferencesResolver effectiveUserPreferencesResolver,
  IHubStreamStore hubStreamStore,
  IDesktopSessionAccessAuthorizer desktopSessionAccessAuthorizer,
  IPublicUrlProvider publicUrlProvider,
  IOptionsMonitor<AppOptions> appOptions,
  ILogger<ViewerHub> logger)
  : HubWithItems<IViewerHubClient>, IViewerHub
{
  private const int MaxHeartbeatSubscriptionBatch = 100;
  private const uint RemoteControlRelayTimeoutSeconds = 30;
  private const uint VncRelayTimeoutSeconds = 30;

  private readonly IHubContext<AgentHub, IAgentHubClient> _agentHub = agentHub;
  private readonly AppDb _appDb = appDb;
  private readonly IOptionsMonitor<AppOptions> _appOptions = appOptions;
  private readonly IAuthorizationService _authorizationService = authorizationService;
  private readonly IDesktopSessionAccessAuthorizer _desktopSessionAccessAuthorizer = desktopSessionAccessAuthorizer;
  private readonly IEffectiveUserPreferencesResolver _effectiveUserPreferencesResolver = effectiveUserPreferencesResolver;
  private readonly IHubStreamStore _hubStreamStore = hubStreamStore;
  private readonly ILogger<ViewerHub> _logger = logger;
  private readonly IPermissionEvaluator _permissionEvaluator = permissionEvaluator;
  private readonly IPublicUrlProvider _publicUrlProvider = publicUrlProvider;
  private readonly IResourceDescriptorFactory _resourceFactory = resourceFactory;
  private readonly TimeProvider _timeProvider = timeProvider;
  private readonly UserManager<AppUser> _userManager = userManager;

  public Activity? SessionActivity
  {
    get => GetItem((Activity?)null);
    set => SetItem(value);
  }

  public Task<HubResult> AddViewerActivity2(AddViewerActivityRequestDto request)
  {
    using var activity = SessionActivity?.StartChildActivity(request.ActivityName);
    _logger.LogInformation("Viewer Activity: {EventName}", request.ActivityName);
    return Task.FromResult(HubResult.Ok());
  }

  public async Task<HubResult> CloseChatSession2(CloseChatSessionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.ChatSend) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      _logger.LogInformation(
        "Closing chat session {SessionId} for device {DeviceId} and process {ProcessId}",
        request.SessionId,
        request.DeviceId,
        request.TargetProcessId);

      var result = await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .CloseChatSession(request.SessionId, request.TargetProcessId);

      return result;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while closing chat session {SessionId} on device {DeviceId}.", request.SessionId, request.DeviceId);
      return HubResult.Fail("Agent could not be reached.");
    }
  }

  public async Task<HubResult> CloseTerminalSession2(CloseTerminalSessionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.TerminalUse) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Forbidden.");
      }

      await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .CloseTerminalSession(request.TerminalId);

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while closing terminal session.");
      return HubResult.Fail("An error occurred.");
    }
  }

  public async Task<HubResult> CreateTerminalSession2(CreateTerminalSessionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.TerminalUse) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Forbidden.");
      }

      var createResult = await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .CreateTerminalSession(request.TerminalId, Context.ConnectionId);

      _logger.LogInformation("Create terminal session.  Success: {IsSuccess}", createResult.IsSuccess);

      return createResult;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while creating terminal session.");
      return HubResult.Fail("An error occurred.");
    }
  }

  public Task<HubResult> DisposeDeviceAccessActivity()
  {
    SessionActivity?.Dispose();
    SessionActivity = null;
    return Task.FromResult(HubResult.Ok());
  }

  public async Task<HubResult<DeviceAccessPermissionsDto>> GetDeviceAccessPermissions2(GetDeviceAccessPermissionsRequestDto request)
  {
    try
    {
      var device = await _appDb.Devices
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == request.DeviceId);

      if (device is null)
      {
        return HubResult.Fail<DeviceAccessPermissionsDto>("Device not found.");
      }

      var principal = Context.User?.ToPrincipalDescriptor();
      if (principal is null)
      {
        return HubResult.Fail<DeviceAccessPermissionsDto>("Unauthorized.");
      }

      var resource = await _resourceFactory.CreateDevice(device, Context.ConnectionAborted);
      var permissionNames = new[]
      {
        PermissionNames.DeviceRead,
        PermissionNames.DeviceOverviewRead,
        PermissionNames.DeviceRemoteControlConnect,
        PermissionNames.DeviceTerminalUse,
        PermissionNames.DeviceChatSend,
        PermissionNames.DeviceFileSystemRead,
        PermissionNames.DeviceLogsRead,
        PermissionNames.DeviceVncRelayConnect,
        PermissionNames.DeviceRemoteControlInteract,
        PermissionNames.DeviceRemoteControlBlockInput,
        PermissionNames.DeviceRemoteControlPrivacyScreen,
        PermissionNames.DeviceClipboardRead,
        PermissionNames.DeviceClipboardWrite,
        PermissionNames.DeviceCtrlAltDelSend
      };
      var decisions = await _permissionEvaluator.EvaluateMany(
        principal,
        permissionNames,
        resource,
        Context.ConnectionAborted);

      if (!decisions[PermissionNames.DeviceRead].Allowed)
      {
        return HubResult.Fail<DeviceAccessPermissionsDto>("Unauthorized.");
      }

      var permissions = new DeviceAccessPermissionsDto(
        decisions[PermissionNames.DeviceOverviewRead].Allowed,
        decisions[PermissionNames.DeviceRemoteControlConnect].Allowed,
        decisions[PermissionNames.DeviceTerminalUse].Allowed,
        decisions[PermissionNames.DeviceChatSend].Allowed,
        decisions[PermissionNames.DeviceFileSystemRead].Allowed,
        decisions[PermissionNames.DeviceLogsRead].Allowed,
        decisions[PermissionNames.DeviceVncRelayConnect].Allowed,
        decisions[PermissionNames.DeviceRemoteControlInteract].Allowed,
        decisions[PermissionNames.DeviceRemoteControlBlockInput].Allowed,
        decisions[PermissionNames.DeviceClipboardRead].Allowed,
        decisions[PermissionNames.DeviceClipboardWrite].Allowed,
        decisions[PermissionNames.DeviceCtrlAltDelSend].Allowed,
        decisions[PermissionNames.DeviceRemoteControlPrivacyScreen].Allowed);

      return HubResult.Ok(permissions);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while resolving device-access permissions for device {DeviceId}.", request.DeviceId);
      return HubResult.Fail<DeviceAccessPermissionsDto>("An error occurred while resolving device permissions.");
    }
  }

  public async Task<HubResult<PwshCompletionsResponseDto>> GetPwshCompletions(PwshCompletionsRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.TerminalUse) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail<PwshCompletionsResponseDto>("Forbidden.");
      }

      var requestWithViewerConnection = request with { ViewerConnectionId = Context.ConnectionId };

      return await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .GetPwshCompletions(requestWithViewerConnection);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting PowerShell command completions.");
      return HubResult.Fail<PwshCompletionsResponseDto>("An error occurred.");
    }
  }

  public override async Task OnConnectedAsync()
  {
    try
    {
      await base.OnConnectedAsync();

      if (Context.User?.TryGetUserId(out var userId) != true)
      {
        _logger.LogCritical("User is null on connect. Client is trying to connect to ViewerHub from an authenticated but invalid context.");
        return;
      }

      var user = await _appDb.Users.FirstOrDefaultAsync(x => x.Id == userId);
      if (user is null)
      {
        _logger.LogCritical("Failed to find user from UserManager.");
        return;
      }

      user.IsOnline = true;
      user.LastLogin = _timeProvider.GetUtcNow();
      await _appDb.SaveChangesAsync();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error during viewer connect.");
    }
  }

  public override async Task OnDisconnectedAsync(Exception? exception)
  {
    try
    {
      await base.OnDisconnectedAsync(exception);

      SessionActivity?.Dispose();
      SessionActivity = null;

      if (Context.User is null)
      {
        _logger.LogCritical("User is null on disconnect. The principal may have been invalidated during the connection lifetime.");
        return;
      }

      var user = await _userManager.GetUserAsync(Context.User);

      if (user is null)
      {
        _logger.LogCritical("Failed to find user from UserManager.");
        return;
      }

      user.IsOnline = false;
      await _userManager.UpdateAsync(user);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error during viewer disconnect.");
    }
  }

  public async Task<HubResult> RefreshDeviceInfo2(RefreshDeviceInfoRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.Read) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .RefreshDeviceInfo();

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while refreshing device info.");
      return HubResult.Fail("An error occurred while refreshing device info.");
    }
  }

  [Obsolete("Use RequestVncSession3. (deprecated 2026-11-30, v0.31.x)")]
  public async Task<HubResult> RequestVncSession2(VncSessionRequestDto sessionRequestDto)
  {
    return await RequestVncSessionCore(ToStartRequest(sessionRequestDto, sessionRequestDto.DeviceId));
  }

  public async Task<HubResult> RequestVncSession3(StartVncSessionRequestDto request)
  {
    return await RequestVncSessionCore(request);
  }

  public async Task<HubResult> SendAgentUpdateTrigger2(SendAgentUpdateTriggerRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.AgentUpdate) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .ReceiveAgentUpdateTrigger();

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending agent update trigger.");
      return HubResult.Fail("An error occurred while sending the agent update trigger.");
    }
  }

  public async Task<HubResult> SendChatMessage2(ChatMessageHubDto dto)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(dto.DeviceId, DeviceResourcePolicies.ChatSend) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      if (!CanUseDesktopSession(dto.DeviceId, dto.TargetSystemSession))
      {
        return HubResult.Fail("The requested desktop session is not authorized.");
      }

      var user = await GetRequiredUser(q => q.Include(u => u.UserPreferences));
      var displayName = await GetDisplayName(user);

      _logger.LogInformation(
        "Chat message sent by user {SenderName} ({SenderEmail}) to device {DeviceId} for session {SessionId}",
        displayName,
        user.Email,
        dto.DeviceId,
        dto.SessionId);

      dto = dto with
      {
        ViewerConnectionId = Context.ConnectionId,
        SenderName = displayName,
        SenderEmail = $"{user.Email}"
      };

      var sendResult = await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .SendChatMessage(dto);

      return sendResult;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending chat message to agent.");
      return HubResult.Fail("Agent could not be reached.");
    }
  }

  public async Task<HubResult> SendPowerStateChange2(SendPowerStateChangeRequestDto request)
  {
    try
    {
      if (request.ChangeType is PowerStateChangeType.None)
      {
        return HubResult.Fail("Invalid power state change type.");
      }

      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.PowerManage) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .ReceivePowerStateChange(request.ChangeType);

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending power state change.");
      return HubResult.Fail("An error occurred while sending the power state change.");
    }
  }

  public async Task<HubResult> SendTerminalInput2(SendTerminalInputRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.TerminalUse) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      var dtoWithViewerConnection = request.Input with { ViewerConnectionId = Context.ConnectionId };

      var sendResult = await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .ReceiveTerminalInput(dtoWithViewerConnection);

      _logger.LogInformation("Terminal input sent to agent. Success: {Success}", sendResult.IsSuccess);

      return sendResult;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending terminal input.");
      return HubResult.Fail("Agent could not be reached.");
    }
  }

  public async Task<HubResult<string>> SendWakeDevice2(SendWakeDeviceRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.WakeSend) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail<string>("Unauthorized.");
      }

      var target = authResult.Value;

      if (string.IsNullOrWhiteSpace(target.PublicIpV4))
      {
        return HubResult.Ok("The target device has no known public IP, so no network neighbors could be found to broadcast the magic packet.");
      }

      var connectionIds = await _appDb.Devices
        .Where(device => device.Id != request.DeviceId &&
                         device.TenantId == target.TenantId &&
                         device.CustomerId == target.CustomerId &&
                         device.PublicIpV4 == target.PublicIpV4 &&
                         device.IsOnline &&
                         device.ConnectionId != string.Empty)
        .Select(device => device.ConnectionId)
        .ToListAsync();

      if (connectionIds.Count == 0)
      {
        return HubResult.Ok($"No online devices sharing public IP {target.PublicIpV4} were found. The target may need an online agent on the same network to be woken.");
      }

      var dto = new WakeDeviceDto([.. request.MacAddresses]);
      await _agentHub.Clients
        .Clients(connectionIds)
        .InvokeWakeDevice(dto);

      return HubResult.Ok($"Magic packet broadcast by {connectionIds.Count} devic{(connectionIds.Count == 1 ? "e" : "es")} with public IP {target.PublicIpV4}.");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending wake device command.");
      return HubResult.Fail<string>("An error occurred while sending the wake command.");
    }
  }

  public async Task<HubResult> StartDeviceAccessActivity2(StartDeviceAccessActivityRequestDto request)
  {
    if (Context.User is null)
    {
      _logger.LogCritical("Failed to get user ID when starting remote access session.");
      return HubResult.Fail("Unauthorized.");
    }

    var authResult = await TryAuthorizeAgainstDevice(request.DeviceId);
    if (!authResult.IsSuccess)
    {
      return HubResult.Fail("Unauthorized.");
    }

    var user = await _userManager.GetUserAsync(Context.User);

    if (user?.UserName is null)
    {
      _logger.LogCritical("Failed to get user name when starting remote access session.");
      return HubResult.Fail("Unauthorized.");
    }

    SessionActivity = DefaultActivitySource.StartDeviceAccessActivity(
      userName: user.UserName,
      userId: user.Id,
      deviceId: request.DeviceId);

    if (Context.User.FindFirstValue(UserClaimTypes.SessionCorrelationId) is {} sessionCorrelationId)
    {
      SessionActivity?.SetTag(ActivityTagKeys.SessionCorrelationId, sessionCorrelationId);
    }

    return HubResult.Ok();
  }

  public async Task<HubResult> SubscribeToDeviceHeartbeats2(SubscribeToDeviceHeartbeatsRequestDto request)
  {
    var deviceIds = request.DeviceIds;
    if (Context.User is null)
    {
      return HubResult.Fail("Not authenticated.");
    }

    if (deviceIds is not { Count: > 0 })
    {
      return HubResult.Ok();
    }

    if (deviceIds.Count > MaxHeartbeatSubscriptionBatch)
    {
      return HubResult.Fail(
        $"Too many device IDs ({deviceIds.Count}). Subscribe at most {MaxHeartbeatSubscriptionBatch} devices per call.");
    }

    var distinctIds = deviceIds.Distinct().ToList();

    var devices = await _appDb.Devices.AsNoTracking()
      .Include(x => x.DeviceGroupMembers)
      .Where(x => distinctIds.Contains(x.Id))
      .ToListAsync();

    var principal = Context.User.ToPrincipalDescriptor();
    if (principal is null)
    {
      return HubResult.Fail("Invalid principal.");
    }

    var requests = new List<PermissionEvaluationRequest>(devices.Count);
    foreach (var device in devices)
    {
      requests.Add(new PermissionEvaluationRequest(
        PermissionNames.DeviceRead,
        await _resourceFactory.CreateDevice(device, Context.ConnectionAborted)));
    }

    var results = await _permissionEvaluator.EvaluateBatch(
      principal,
      requests,
      Context.ConnectionAborted);

    for (var index = 0; index < results.Count; index++)
    {
      if (results[requests[index]].Allowed)
      {
        var deviceId = requests[index].Resource.Id
          ?? throw new InvalidOperationException($"Device resource for request {index} has no ID.");
        await Groups.AddToGroupAsync(Context.ConnectionId, HubGroupNames.DeviceHeartbeat(deviceId));
      }
    }

    return HubResult.Ok();
  }

  public async Task<HubResult> TestVncConnection2(TestVncConnectionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.VncRelayConnect) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      return await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .TestVncConnection(request.Port);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while testing VNC connection.");
      return HubResult.Fail("An error occurred while testing the VNC connection.");
    }
  }

  public async Task<HubResult> UninstallAgent2(UninstallAgentRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.Delete) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      _logger.LogInformation(
        "Agent uninstall command sent by user: {UserName}.  Device: {DeviceId}",
        Context.UserIdentifier,
        request.DeviceId);

      await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .UninstallAgent(request.Reason);

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while uninstalling agent.");
      return HubResult.Fail("An error occurred while uninstalling the agent.");
    }
  }

  public async Task<HubResult> UnsubscribeFromDeviceHeartbeats2(UnsubscribeFromDeviceHeartbeatsRequestDto request)
  {
    var deviceIds = request.DeviceIds;
    if (deviceIds is not { Count: > 0 })
    {
      return HubResult.Ok();
    }

    foreach (var deviceId in deviceIds.Distinct())
    {
      await Groups.RemoveFromGroupAsync(Context.ConnectionId, HubGroupNames.DeviceHeartbeat(deviceId));
    }

    return HubResult.Ok();
  }

  public async Task<HubResult> UploadFile(
    FileUploadMetadata fileUploadMetadata,
    ChannelReader<byte[]> fileStream)
  {
    try
    {

      var deviceId = fileUploadMetadata.DeviceId;

      if (await TryAuthorizeAgainstDevice(deviceId, DeviceResourcePolicies.FileSystemTransferUpload) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      var maxUploadSize = _appOptions.CurrentValue.MaxFileTransferSize;
      if (maxUploadSize > 0 && fileUploadMetadata.FileSize > maxUploadSize)
      {
        return HubResult.Fail($"File size exceeds the maximum allowed size of {maxUploadSize} bytes.");
      }

      var device = authResult.Value;
      if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
      {
        _logger.LogWarning("Device {DeviceId} is not online.", deviceId);
        return HubResult.Fail("Device is not currently online.", OperationFailureCode.DeviceOffline);
      }

      var streamId = Guid.NewGuid();
      using var signaler = _hubStreamStore.GetOrCreate<byte[]>(streamId, HubStreamExpiration.FileTransfer);

      var uploadRequest = new FileUploadHubDto(
        streamId,
        fileUploadMetadata.TargetDirectory,
        fileUploadMetadata.FileName,
        fileUploadMetadata.FileSize,
        fileUploadMetadata.Overwrite);

      // Asynchronously write the client's stream to the channel.
      var writeTask = signaler.WriteFromChannelReader(fileStream, Context.ConnectionAborted);

      var receiveResult = await _agentHub.Clients
        .Client(device.ConnectionId)
        .DownloadFileFromViewer(uploadRequest)
        .WaitAsync(Context.ConnectionAborted);

      if (receiveResult is null || !receiveResult.IsSuccess)
      {
        var reason = receiveResult?.Reason ?? "Agent did not respond.";
        _logger.LogWarning("Device {DeviceId} failed to download file {FileName}.  Reason: {Reason}",
          deviceId,
          fileUploadMetadata.FileName,
          reason);

        signaler.SetWriteCompleted();
        try
        {
          await writeTask;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
        {
          // Completing the writer ends the pump with one of these. Anything else is a real fault.
        }
        catch (Exception ex)
        {
          _logger.LogError(ex, "Error stopping file stream for {FileName} to device {DeviceId}",
            fileUploadMetadata.FileName, deviceId);
        }

        return HubResult.Fail($"Agent failed to download file: {reason}");
      }

      // Await the write task to ensure all data is sent or an error occurs.
      try
      {
        await writeTask;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Error writing file stream for {FileName} to device {DeviceId}",
          fileUploadMetadata.FileName, fileUploadMetadata.DeviceId);
        return HubResult.Fail("An error occurred while writing the file stream.");
      }

      return HubResult.Ok();
    }
    catch (OperationCanceledException)
    {
      _logger.LogInformation("File upload was canceled by the user for file {FileName} to device {DeviceId}",
        fileUploadMetadata.FileName,
        fileUploadMetadata.DeviceId);
      return HubResult.Fail("File upload was canceled.");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error uploading file {FileName} to device {DeviceId}",
        fileUploadMetadata.FileName, fileUploadMetadata.DeviceId);
      return HubResult.Fail("An error occurred during file upload.");
    }
  }

  /// <summary>
  /// Reads the relay pair token out of a legacy request URI, whose origin is discarded. A missing URI
  /// carries no token, so the request is refused downstream instead of dialing with a partial one.
  /// </summary>
  private static string ExtractAccessToken(Uri? websocketUri)
  {
    return websocketUri is null
      ? string.Empty
      : QueryHelpers.ParseQuery(websocketUri.Query)["accessToken"].ToString();
  }

  private static Task<string> GetDisplayName(AppUser user, string fallbackName = "Admin")
  {
    var displayName = user.UserPreferences
      ?.FirstOrDefault(x => x.Name == UserPreferenceNames.UserDisplayName)
      ?.Value;

    if (string.IsNullOrWhiteSpace(displayName))
    {
      displayName = user.UserName ?? fallbackName;
    }

    return displayName.AsTaskResult();
  }

  /// <summary>
  /// Maps a legacy request, which carried the whole relay URI, onto the pair identifiers. The URI's origin
  /// is discarded, since only this server chooses where a device dials.
  /// </summary>
  private static StartVncSessionRequestDto ToStartRequest(VncSessionRequestDto legacy, Guid deviceId)
  {
    return new StartVncSessionRequestDto(
      legacy.SessionId,
      ExtractAccessToken(legacy.WebsocketUri),
      deviceId,
      legacy.Port);
  }

  private bool CanUseDesktopSession(Guid deviceId, int systemSessionId)
  {
    var principal = Context.User?.ToPrincipalDescriptor();
    return principal is not null &&
      _desktopSessionAccessAuthorizer.CanUse(principal, deviceId, systemSessionId);
  }

  private async Task<HubResult<string>> GetDisplayName(Guid userId)
  {
    var user = await _userManager.Users
      .AsNoTracking()
      .Include(x => x.UserPreferences)
      .FirstOrDefaultAsync(x => x.Id == userId);

    if (user is null)
    {
      _logger.LogError("User not found.");
      return HubResult.Fail<string>("User not found.");
    }

    var displayName = user.UserPreferences
      ?.FirstOrDefault(x => x.Name == UserPreferenceNames.UserDisplayName)
      ?.Value;

    if (string.IsNullOrWhiteSpace(displayName))
    {
      displayName = user.UserName ?? "";
    }
    return HubResult.Ok(displayName);
  }

  private async Task<AppUser> GetRequiredUser(Func<IQueryable<AppUser>, IQueryable<AppUser>>? includeBuilder = null)
  {
    if (!TryGetUserId(out var userId))
    {
      throw new UnauthorizedAccessException("Failed to get user ID.");
    }

    var query = _userManager.Users.AsNoTracking();

    if (includeBuilder is not null)
    {
      query = includeBuilder.Invoke(query);
    }

    var user = await query.FirstOrDefaultAsync(x => x.Id == userId);

    Guard.IsNotNull(user);
    return user;
  }

  private async Task<HubResult> RequestVncSessionCore(StartVncSessionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.VncRelayConnect) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      if (!authResult.Value.IsOnline || string.IsNullOrWhiteSpace(authResult.Value.ConnectionId))
      {
        return HubResult.Fail("Device is not currently online.", OperationFailureCode.DeviceOffline);
      }

      if (string.IsNullOrWhiteSpace(request.RelayAccessToken))
      {
        return HubResult.Fail("A relay access token is required.");
      }

      if (_publicUrlProvider.TryGetBaseUrl() is not { } baseUrl)
      {
        return HubResult.Fail(
          "This server has no configured public URL, so it cannot tell the device where to connect.");
      }

      if (Context.User is null)
      {
        return HubResult.Fail("User is null.");
      }

      if (!TryGetUserId(out var userId))
      {
        return HubResult.Fail("Failed to get user ID.");
      }

      var user = await _userManager.Users
        .AsNoTracking()
        .Include(x => x.UserPreferences)
        .FirstOrDefaultAsync(x => x.Id == userId);

      if (user is null)
      {
        return HubResult.Fail("User not found.");
      }

      var notifyUser = await _effectiveUserPreferencesResolver.GetNotifyUserOnSessionStart(
        authResult.Value.TenantId,
        userId,
        Context.ConnectionAborted);

      var displayNameResult = await GetDisplayName(userId);
      if (!displayNameResult.IsSuccess)
      {
        return HubResult.Fail(displayNameResult.Reason ?? "Failed to resolve display name.");
      }

      var displayName = displayNameResult.Value;
      
      var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();

      _logger.LogInformation(
        "Starting VNC session requested by user {DisplayName} ({UserId}) for device {DeviceId} from IP {RemoteIp}.",
        displayName,
        userId,
        request.DeviceId,
        remoteIp);

      var device = authResult.Value;

      if (string.IsNullOrWhiteSpace(displayName))
      {
        displayName = user.UserName ?? "";
      }

      var agentRequest = new VncSessionRequestDto(
        request.SessionId,
        RelayUriBuilder.Build(
          new Uri(baseUrl).ToWebsocketUri(),
          AppConstants.WebSocketRelayPath,
          request.SessionId,
          request.RelayAccessToken,
          RelayRole.Responder,
          VncRelayTimeoutSeconds),
        Context.ConnectionId,
        request.DeviceId,
        notifyUser,
        request.Port)
      {
        ViewerName = displayName
      };

      return await _agentHub.Clients
        .Client(device.ConnectionId)
        .CreateVncSession(agentRequest);
    }
    catch (Exception ex)
    {
      const string reason = "An error occurred while requesting the VNC session.";
      _logger.LogError(ex, reason);
      return HubResult.Fail(reason);
    }
  }

  private async Task<HubResult<Device>> TryAuthorizeAgainstDevice(
    Guid deviceId,
    string? policyName = null,
    [CallerMemberName] string? callerName = null)
  {
    if (Context.User is null)
    {
      _logger.LogCritical("User is null.  Authorize tag should have prevented this.");
      return HubResult.Fail<Device>("User is null.  Authorize tag should have prevented this.");
    }

    var device = await _appDb.Devices
      .AsNoTracking()
      .FirstOrDefaultAsync(x => x.Id == deviceId);

    if (device is null)
    {
      _logger.LogWarning("Device {DeviceId} not found.", deviceId);
      return HubResult.Fail<Device>("Device not found.");
    }

    var authResult = await _authorizationService.AuthorizeAsync(
      Context.User,
      device,
      policyName ?? DeviceResourcePolicies.Read);

    if (authResult.Succeeded)
    {
      return HubResult.Ok(device);
    }

    _logger.LogCritical(
      "Unauthorized agent access attempted by user: {UserName}.  Device: {DeviceId}.  Method: {MemberName}.",
      Context.UserIdentifier,
      deviceId,
      callerName);

    return HubResult.Fail<Device>("Unauthorized.");
  }

  private bool TryGetTenantId(
    out Guid tenantId,
    [CallerMemberName] string callerName = "")
  {
    tenantId = Guid.Empty;
    if (Context.User?.TryGetTenantId(out tenantId) == true)
    {
      return true;
    }

    _logger.LogError("TenantId claim is unexpected missing when calling {MemberName}.", callerName);
    return false;
  }

  private bool TryGetUserId(
    out Guid userId,
    [CallerMemberName] string callerName = "")
  {
    userId = Guid.Empty;
    if (Context.User?.TryGetUserId(out userId) == true)
    {
      return true;
    }

    _logger.LogError("UserId claim is unexpected missing when calling {MemberName}.", callerName);
    return false;
  }
}
