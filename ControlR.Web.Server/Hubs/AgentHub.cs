using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using Microsoft.AspNetCore.SignalR;
using ControlR.Web.Server.Services.AgentAuthentication;
using ControlR.Web.Server.Services.AgentHeartbeat;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Libraries.Shared.Logging;
using ControlR.Web.Server.Extensions.Dtos.Internal;

namespace ControlR.Web.Server.Hubs;

public partial class AgentHub(
  AppDb appDb,
  TimeProvider timeProvider,
  IHubContext<ViewerHub, IViewerHubClient> viewerHub,
  IAgentAuthenticationManager authenticationManager,
  IDeviceManager deviceManager,
  IHubStreamStore hubStreamStore,
  IAgentVersionProvider agentVersionProvider,
  IOptions<DeveloperOptions> developerOptions,
  IOptions<ServerLifecycleOptions> serverOptions,
  IAgentHeartbeatQueue heartbeatQueue,
  IScriptCatchUpService scriptCatchUp,
  ILogger<AgentHub> logger) : HubWithItems<IAgentHubClient>, IAgentHub
{
  private readonly IAgentVersionProvider _agentVersionProvider = agentVersionProvider;
  private readonly AppDb _appDb = appDb;
  private readonly IAgentAuthenticationManager _authenticationManager = authenticationManager;
  private readonly IOptions<DeveloperOptions> _developerOptions = developerOptions;
  private readonly IDeviceManager _deviceManager = deviceManager;
  private readonly IAgentHeartbeatQueue _heartbeatQueue = heartbeatQueue;
  private readonly IHubStreamStore _hubStreamStore = hubStreamStore;
  private readonly ILogger<AgentHub> _logger = logger;
  private readonly IScriptCatchUpService _scriptCatchUp = scriptCatchUp;
  private readonly IOptions<ServerLifecycleOptions> _serverOptions = serverOptions;
  private readonly TimeProvider _timeProvider = timeProvider;
  private readonly IHubContext<ViewerHub, IViewerHubClient> _viewerHub = viewerHub;

  private InternalDtos.DeviceResponseDto? Device
  {
    // Same dictionary and the same guard as Identity.
    get
    {
      lock (Context.Items)
      {
        return GetItem<InternalDtos.DeviceResponseDto?>(null, nameof(Device));
      }
    }
    set
    {
      lock (Context.Items)
      {
        SetItem(value, nameof(Device));
      }
    }
  }

  /// <summary>
  ///   Set once by the handshake. A heartbeat is accepted without a signature because this is set.
  /// </summary>
  private AgentConnectionIdentity? Identity
  {
    // SignalR does not serialize invocations on one connection, so a beat reads this while a
    // re-handshake writes it. Context.Items is not thread-safe, hence the lock.
    get
    {
      lock (Context.Items)
      {
        return GetItem<AgentConnectionIdentity?>(null, nameof(Identity));
      }
    }
    set
    {
      lock (Context.Items)
      {
        SetItem(value, nameof(Identity));
      }
    }
  }

  /// <summary>
  ///   Proves the caller holds the device's private key and adopts its identity. The signature lives
  ///   only here, which is what lets <see cref="SendDeviceHeartbeat"/> go unsigned. Also claims the row
  ///   for this connection, so a later disconnect can only release its own claim.
  /// </summary>
  public async Task<HubResult<InternalDtos.DeviceResponseDto>> AuthenticateAgent(
    SignedDto<DeviceUpdateRequestDto> signedDto)
  {
    try
    {
      var agentDto = signedDto.Dto;
      var device = await _appDb.Devices
        .IgnoreQueryFilters()
        .FirstOrDefaultAsync(x => x.Id == agentDto.Id);

      var admission = _authenticationManager.CheckAdmission(agentDto.Id, device);
      if (!admission.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(admission.Reason);
      }

      var trust = _authenticationManager.VerifySignature(signedDto, device);
      if (!trust.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(trust.Reason);
      }

      if (_serverOptions.Value.DecommissionServer)
      {
        await HandleAgentUpdateForDecommission(agentDto, device);
        return HubResult.Fail<InternalDtos.DeviceResponseDto>("Server is decommissioned.");
      }

      var revocation = await CheckInstallerKeyRevocation(device);
      if (!revocation.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(revocation.Reason);
      }

      var tenant = await _authenticationManager.ResolveTenant(agentDto, device);
      if (!tenant.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(tenant.Reason);
      }

      var identity = new AgentConnectionIdentity(agentDto.Id, tenant.Value);

      // The tenant is the server's decision, not the caller's, so it goes on the DTO here.
      var updateResult = await ApplyDeviceUpdate(agentDto with { TenantId = tenant.Value }, trust.Value);

      // Only set the identity after the row is written, so a failed handshake cannot leave the
      // connection accepting unsigned beats.
      if (updateResult.IsSuccess)
      {
        var previous = Identity;
        Identity = identity;

        // A handshake can assign a new device id. Release the old row or that device stays online with
        // nobody beating for it. Compare against the value just adopted, not a re-read of Identity,
        // which a concurrent handshake could have changed.
        if (previous is { } old && old.DeviceId != identity.DeviceId)
        {
          await _deviceManager.MarkDeviceOffline(old.DeviceId, Context.ConnectionId, _timeProvider.GetLocalNow(), Context.ConnectionAborted);
        }

        TriggerCatchUp(identity.DeviceId, identity.TenantId);
      }

      return updateResult;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while authenticating agent.");
      return HubResult.Fail<InternalDtos.DeviceResponseDto>("An error occurred while authenticating the device.");
    }
  }

  public ChannelReader<byte[]> GetFileStreamFromViewer(FileUploadHubDto dto)
  {
    if (!_hubStreamStore.TryGet<byte[]>(dto.StreamId, out var signaler))
    {
      _logger.LogWarning("No signaler found for file upload stream ID: {StreamId}", dto.StreamId);
      var errorChannel = Channel.CreateUnbounded<byte[]>();
      errorChannel.Writer.TryComplete(new InvalidOperationException("No signaler found for stream."));
      return errorChannel.Reader;
    }

    _logger.LogInformation("Agent is starting to read file upload stream for: {FileName}", dto.FileName);

    _ = Task.Run(async () =>
    {
      try
      {
        await signaler.Reader.Completion;
        _logger.LogInformation("Agent has finished reading file upload stream for: {FileName}", dto.FileName);
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Error reading file upload stream for: {FileName}", dto.FileName);
      }
    });

    return signaler.Reader;
  }

  public override async Task OnDisconnectedAsync(Exception? exception)
  {
    try
    {
      if (Device is { } cachedDeviceDto)
      {
        var lastSeen = _timeProvider.GetLocalNow();

        // MarkDeviceOffline conditions its write on this connection still owning the row. A read
        // before the write would let a handshake landing in between get clobbered.
        // ConnectionAborted is already cancelled by the time a disconnect runs, so this cleanup cannot use it.
        var offlineResult = await _deviceManager.MarkDeviceOffline(
          cachedDeviceDto.Id,
          Context.ConnectionId,
          lastSeen,
          CancellationToken.None);

        if (offlineResult.IsSuccess)
        {
          var offlineDto = await GetOfflineDeviceDto(cachedDeviceDto.Id, lastSeen, CancellationToken.None);

          if (offlineDto is { } offlinePayload)
          {
            await SendDeviceUpdate(cachedDeviceDto.Id, offlinePayload);
          }
        }
        else
        {
          _logger.LogDebug(
            "Skipping offline update for device {DeviceId}. Connection {ConnectionId} no longer owns it. {Reason}",
            cachedDeviceDto.Id,
            Context.ConnectionId,
            offlineResult.Reason);
        }
      }

      await base.OnDisconnectedAsync(exception);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error during device disconnect.");
    }
  }

  public async Task<bool> SendChatResponse(ChatResponseHubDto responseDto)
  {
    try
    {
      _logger.LogInformation(
        "Sending chat response to viewer {ViewerConnectionId} for session {SessionId}",
        responseDto.ViewerConnectionId,
        responseDto.SessionId);

      return await _viewerHub.Clients
        .Client(responseDto.ViewerConnectionId)
        .ReceiveChatResponse(responseDto);
    }
    catch (IOException ex) when (ex.Message.Contains("does not exist"))
    {
      _logger.LogWarning(
        "Viewer {ViewerConnectionId} for chat session {SessionId} is no longer connected.",
        responseDto.ViewerConnectionId,
        responseDto.SessionId);
      await Clients.Caller.CloseChatSession(responseDto.SessionId, responseDto.DesktopSessionProcessId);
      return false;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error forwarding chat response to viewer.");
      return false;
    }
  }

  public async Task SendDesktopPreviewStream(Guid streamId, ChannelReader<byte[]> jpegChunks)
  {
    try
    {
      _logger.LogInformation("Receiving desktop preview stream for stream ID: {StreamId}", streamId);

      await ProcessAgentStream(
        streamId,
        jpegChunks,
        async signaler => await signaler.WriteFromChannelReader(jpegChunks, Context.ConnectionAborted),
        "desktop preview");

      _logger.LogInformation("Desktop preview stream completed for stream ID: {StreamId}", streamId);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while receiving desktop preview stream for stream ID: {StreamId}", streamId);
    }
  }

  /// <summary>
  ///   Accepts telemetry for a connection the handshake already vouched for and hands it to the sink.
  /// </summary>
  public async Task<HubResult> SendDeviceHeartbeat(DeviceUpdateRequestDto dto)
  {
    if (Identity is not { } identity)
    {
      _logger.LogWarning(
        "Rejected heartbeat from unauthenticated connection {ConnectionId} naming device {DeviceId}.",
        Context.ConnectionId,
        dto.Id);
      return HubResult.Fail(AgentHubRejectionReasons.NotAuthenticated, OperationFailureCode.HeartbeatNotAuthenticated);
    }

    if (identity.DeviceId != dto.Id)
    {
      _logger.LogWarning(
        "Rejected heartbeat naming device {DeviceId}. Connection {ConnectionId} authenticated as {AuthenticatedDeviceId}.",
        dto.Id,
        Context.ConnectionId,
        identity.DeviceId);

      return HubResult.Fail(AgentHubRejectionReasons.DeviceMismatch, OperationFailureCode.HeartbeatDeviceMismatch);
    }

    try
    {
      var heartbeatItem = new AgentHeartbeatBatchItem(dto, identity.TenantId, Context.ConnectionId, _timeProvider.GetLocalNow());
      if (!_heartbeatQueue.TryEnqueue(heartbeatItem))
      {
        // A dropped beat must report failure, or the agent thinks its beat landed while the row goes
        // stale. No device id in the template, because the dedupe key includes the arguments and this
        // should fire once, not once per device.
        _logger.LogWarningDeduped(
          "Dropping heartbeats. The heartbeat queue is at capacity, so beats past the cap are discarded " +
          "until the drain catches up. The sink logs the running total when it stops.");

        return HubResult.Fail(AgentHubRejectionReasons.ServerSaturated, OperationFailureCode.HeartbeatServerSaturated);
      }

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while admitting a heartbeat for device {DeviceId}.", dto.Id);
      return HubResult.Fail("An error occurred while admitting the heartbeat.");
    }
  }

  public async Task SendDirectoryContentsStream(Guid streamId, bool directoryExists,
    ChannelReader<InternalDtos.FileSystemEntryDto[]> entryChunks)
  {
    try
    {
      await ProcessAgentStream(
        streamId,
        entryChunks,
        async signaler =>
        {
          signaler.Metadata = directoryExists;
          await signaler.WriteFromChannelReader(entryChunks, Context.ConnectionAborted);
        },
        "directory contents");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error handling directory contents stream {StreamId}", streamId);
    }
  }

  public async Task<HubResult> SendFileContentStream(Guid streamId, ChannelReader<byte[]> stream)
  {
    try
    {
      _logger.LogInformation("Setting file download stream for stream ID: {StreamId}", streamId);

      await ProcessAgentStream(
        streamId,
        stream,
        async signaler => await signaler.WriteFromChannelReader(stream, Context.ConnectionAborted),
        "file download");

      _logger.LogInformation("File download stream completed for stream ID: {StreamId}", streamId);
      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error handling file download stream {StreamId}", streamId);
      return HubResult.Fail("An error occurred while handling the file download stream.");
    }
  }

  public async Task SendSubdirectoriesStream(Guid streamId, ChannelReader<InternalDtos.FileSystemEntryDto[]> subdirectoryChunks)
  {
    try
    {
      await ProcessAgentStream(
        streamId,
        subdirectoryChunks,
        async signaler => await signaler.WriteFromChannelReader(subdirectoryChunks, Context.ConnectionAborted),
        "subdirectories");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error handling subdirectories stream {StreamId}", streamId);
      throw;
    }
  }

  public async Task SendTerminalOutputToViewer(string viewerConnectionId, TerminalOutputDto outputDto)
  {
    try
    {
      await _viewerHub.Clients
        .Client(viewerConnectionId)
        .ReceiveTerminalOutput(outputDto);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending terminal output to viewer.");
    }
  }

  private static async Task DrainChannelReader<T>(ChannelReader<T> reader)
  {
    try
    {
      // Consume any remaining items in the channel to prevent SignalR streaming errors
      await foreach (var _ in reader.ReadAllAsync())
      {
        // Discard the data
      }
    }
    catch
    {
      // Ignore errors while draining
    }
  }

  /// <summary>
  ///   Persists a handshake's device update and broadcasts the result. Also reached through the
  ///   obsolete <c>UpdateDeviceSigned</c> shim.
  /// </summary>
  private async Task<HubResult<InternalDtos.DeviceResponseDto>> ApplyDeviceUpdate(
    DeviceUpdateRequestDto deviceDto,
    string? newDevicePublicKey)
  {
    var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress;
    var connectionContext = new DeviceConnectionContext(
      ConnectionId: Context.ConnectionId,
      RemoteIpAddress: remoteIp,
      LastSeen: _timeProvider.GetLocalNow(),
      IsOnline: true
    );

    // Self-bootstrap is the only path that may create a row or adopt a key. Every other handshake
    // updates a device that already enrolled with a stored key.
    var updateResult = _developerOptions.Value.AllowAgentsToSelfBootstrap
      ? Result.Ok(await _deviceManager.AddOrUpdate(deviceDto, connectionContext, publicKeyBase64: newDevicePublicKey))
      : await _deviceManager.UpdateDevice(deviceDto, connectionContext);

    if (!updateResult.IsSuccess)
    {
      return HubResult.Fail<InternalDtos.DeviceResponseDto>(updateResult.Reason);
    }

    var deviceEntity = updateResult.Value;

    // The provider decides this, not the hub. The sink asks the same provider on every beat, so both
    // paths have to agree.
    var isOutdated = await _agentVersionProvider.IsAgentOutdated(deviceEntity.AgentVersion);
    Device = deviceEntity.ToInternalResponseDto(isOutdated);

    await SendDeviceUpdate(deviceEntity.Id, Device);

    return HubResult.Ok(Device);
  }

  /// <summary>
  ///   Refuses the handshake under a revoked installer key that blocks auth or calls for an uninstall, sending
  ///   the uninstall command first. A device enrolled before the key link existed is out of reach.
  /// </summary>
  private async Task<HubResult> CheckInstallerKeyRevocation(Device? device)
  {
    if (device?.AgentInstallerKeyId is not { } keyId)
    {
      return HubResult.Ok();
    }

    // No tenant predicate: the id comes off the device row, whose link DevicesController writes only
    // after matching the key's tenant. Filtering here would admit the handshake on a mismatch.
    var key = await _appDb.AgentInstallerKeys
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.Id == keyId);

    if (key?.RevokedAt is null)
    {
      return HubResult.Ok();
    }

    var reason = InstallerKeyRevocationPolicy.RevocationMessage;

    if (InstallerKeyRevocationPolicy.Uninstalls(key))
    {
      _logger.LogInformation(
        "Commanding uninstall for device {DeviceId} because installer key {KeyId} was revoked.",
        device.Id,
        key.Id);

      try
      {
        await Clients.Caller.UninstallAgent(reason);
      }
      catch (Exception ex) when (ex is not OperationCanceledException)
      {
        _logger.LogWarning(
          ex,
          "Could not command the uninstall for device {DeviceId} under revoked installer key {KeyId}.",
          device.Id,
          key.Id);
      }

      // Naming the row's own connection keeps the write conditional on that claim, and passing its
      // stored LastSeen leaves the device's last check-in intact.
      var offline = await _deviceManager.MarkDeviceOffline(device.Id, device.ConnectionId, device.LastSeen, Context.ConnectionAborted);
      if (offline.IsSuccess && await GetOfflineDeviceDto(device.Id, device.LastSeen, Context.ConnectionAborted) is { } offlineDto)
      {
        await SendDeviceUpdate(device.Id, offlineDto);
      }

      return HubResult.Fail(reason);
    }

    // Revocation always stops new installs. This flag is what also refuses an already-enrolled device.
    return key.RevokeBlocksAuth
      ? HubResult.Fail(reason)
      : HubResult.Ok();
  }

  /// <summary>
  ///   Maps the disconnect payload from the stored row. The beat path does not refresh the DTO cached
  ///   on the connection, so mapping from that cache would republish connect-time metrics as current.
  /// </summary>
  private Task<InternalDtos.DeviceResponseDto?> GetOfflineDeviceDto(
    Guid deviceId,
    DateTimeOffset lastSeen,
    CancellationToken cancellationToken) =>
    DeviceOfflineReader.Read(_appDb, _agentVersionProvider, deviceId, lastSeen, cancellationToken);

  private async Task HandleAgentUpdateForDecommission(
    DeviceUpdateRequestDto agentDto,
    Device? device = null)
  {
    _logger.LogInformation(
          "Rejecting device update from agent {AgentName} because server is decommissioned.",
          agentDto.Name);

    await Clients.Caller.UninstallAgent("Server has been decommissioned.");

    if (device is not null)
    {
      _appDb.Devices.Remove(device);
    }

    await _appDb.SaveChangesAsync();
  }

  /// <summary>
  ///   Writes an agent's ChannelReader to a signaler. The channel is drained on error or cancellation
  ///   so a broken stream does not take the SignalR connection down with it.
  /// </summary>
  private async Task ProcessAgentStream<T>(
    Guid streamId,
    ChannelReader<T> agentStream,
    Func<HubStreamSignaler<T>, Task> processSignaler,
    string streamType,
    [CallerMemberName] string callerName = "")
  {
    try
    {
      if (!_hubStreamStore.TryGet<T>(streamId, out var signaler))
      {
        _logger.LogWarning("No signaler found for {StreamType} stream ID: {StreamId}", streamType, streamId);
        await DrainChannelReader(agentStream);
        throw new InvalidOperationException($"No signaler found for {streamType} stream.");
      }
      await processSignaler.Invoke(signaler);
    }
    catch (OperationCanceledException)
    {
      _logger.LogInformation("{StreamType} stream {StreamId} was canceled in method {CallerName}. ",
        streamType, streamId, callerName);

      await DrainChannelReader(agentStream);
    }
    catch (Exception)
    {
      await DrainChannelReader(agentStream);
      throw;
    }
  }

  private async Task SendDeviceUpdate(Guid deviceId, InternalDtos.DeviceResponseDto dto)
  {
    await _viewerHub.Clients
      .Group(HubGroupNames.DeviceHeartbeat(deviceId))
      .ReceiveDeviceUpdate(dto);
  }

  private void TriggerCatchUp(Guid deviceId, Guid tenantId)
  {
    _ = Task.Run(async () =>
    {
      try
      {
        await _scriptCatchUp.RunMissedForDevice(deviceId, tenantId, Context.ConnectionAborted);
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Script catch-up failed for device {DeviceId}.", deviceId);
      }
    });
  }
}
