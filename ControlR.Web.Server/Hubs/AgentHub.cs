using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Hubs.Clients;
using Microsoft.AspNetCore.SignalR;
using ControlR.Web.Server.Services.AgentHeartbeat;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Libraries.Shared.Logging;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Extensions.Dtos.Internal;

namespace ControlR.Web.Server.Hubs;

public partial class AgentHub(
  AppDb appDb,
  TimeProvider timeProvider,
  IHubContext<ViewerHub, IViewerHubClient> viewerHub,
  IDeviceManager deviceManager,
  IDeviceConnectionRegistry deviceConnectionRegistry,
  IHubStreamStore hubStreamStore,
  IAgentVersionProvider agentVersionProvider,
  IOptions<AppOptions> appOptions,
  IOptions<DeveloperOptions> developerOptions,
  IOptions<ServerLifecycleOptions> serverOptions,
  IEd25519KeyProvider keyProvider,
  IAgentHeartbeatQueue heartbeatQueue,
  IScriptCatchUpService scriptCatchUp,
  ILogger<AgentHub> logger) : HubWithItems<IAgentHubClient>, IAgentHub
{
  private readonly IAgentVersionProvider _agentVersionProvider = agentVersionProvider;
  private readonly AppDb _appDb = appDb;
  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IOptions<DeveloperOptions> _developerOptions = developerOptions;
  private readonly IDeviceConnectionRegistry _deviceConnectionRegistry = deviceConnectionRegistry;
  private readonly IDeviceManager _deviceManager = deviceManager;
  private readonly IAgentHeartbeatQueue _heartbeatQueue = heartbeatQueue;
  private readonly IHubStreamStore _hubStreamStore = hubStreamStore;
  private readonly IEd25519KeyProvider _keyProvider = keyProvider;
  private readonly ILogger<AgentHub> _logger = logger;
  private readonly IScriptCatchUpService _scriptCatchUp = scriptCatchUp;
  private readonly IOptions<ServerLifecycleOptions> _serverOptions = serverOptions;
  private readonly TimeProvider _timeProvider = timeProvider;
  private readonly IHubContext<ViewerHub, IViewerHubClient> _viewerHub = viewerHub;

  private InternalDtos.DeviceResponseDto? Device
  {
    // Same dictionary as Identity, and SignalR does not serialize invocations on one connection, so
    // guard reads and writes against a concurrent handshake or disconnect.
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
  ///   Set once by the handshake. A heartbeat is trusted only because this is present, so it is the
  ///   thing that makes an unsigned beat safe to accept.
  /// </summary>
  private AgentConnectionIdentity? Identity
  {
    // SignalR does not serialize invocations on one connection: a timer beat reads this while a
    // concurrent re-handshake writes it. Context.Items is not guaranteed thread-safe, so guard it.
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
  ///   Proves the caller holds the device's private key and adopts its identity. Everything that needs
  ///   the signature lives here, which is what lets <see cref="SendDeviceHeartbeat"/> go unsigned.
  ///   Also claims the row for this connection, so a later disconnect can only release its own claim.
  /// </summary>
  public async Task<HubResult<InternalDtos.DeviceResponseDto>> AuthenticateAgent(
    SignedDto<DeviceUpdateRequestDto> signedDto)
  {
    try
    {
      var agentDto = signedDto.Dto;
      var allowSelfBootstrap = _developerOptions.Value.AllowAgentsToSelfBootstrap;
      var device = await _appDb.Devices
        .IgnoreQueryFilters()
        .FirstOrDefaultAsync(x => x.Id == agentDto.Id);

      var admission = CheckAdmission(agentDto.Id, device, allowSelfBootstrap);
      if (!admission.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(admission.Reason);
      }

      var trust = VerifySignature(signedDto, device, allowSelfBootstrap);
      if (!trust.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(trust.Reason);
      }

      if (_serverOptions.Value.DecommissionServer)
      {
        await HandleAgentUpdateForDecommission(agentDto, device);
        return HubResult.Fail<InternalDtos.DeviceResponseDto>("Server is decommissioned.");
      }

      var tenant = await ResolveTenant(agentDto, device, allowSelfBootstrap);
      if (!tenant.IsSuccess)
      {
        return HubResult.Fail<InternalDtos.DeviceResponseDto>(tenant.Reason);
      }

      var authenticated = new AuthenticatedAgentUpdate(
        new AgentConnectionIdentity(agentDto.Id, tenant.Value.TenantId),
        tenant.Value,
        device,
        trust.Value);

      var updateResult = await ApplyDeviceUpdate(authenticated);

      // Only after the row is claimed. A connection that authenticated but failed to write would
      // otherwise keep accepting unsigned beats for a row the handshake never took.
      if (updateResult.IsSuccess)
      {
        var previous = Identity;
        Identity = authenticated.Identity;

        // A handshake can assign a new device id. The old row still names this connection, so release
        // that claim or the previous device stays "online" forever with nobody beating for it. Compare
        // against the value just adopted, not a re-read of the shared property a concurrent handshake
        // could have changed.
        if (previous is { } old && old.DeviceId != authenticated.Identity.DeviceId)
        {
          await _deviceManager.MarkDeviceOffline(old.DeviceId, Context.ConnectionId, _timeProvider.GetLocalNow());
        }

        TriggerCatchUp(authenticated.Identity.DeviceId, authenticated.Identity.TenantId);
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

        // The manager's write is conditioned on this connection still owning the row. A read before
        // the write would leave a window where a handshake that landed in between was clobbered and a
        // connected agent stored as offline.
        var offlineResult = await _deviceManager.MarkDeviceOffline(
          cachedDeviceDto.Id,
          Context.ConnectionId,
          lastSeen);

        if (offlineResult.IsSuccess)
        {
          var offlineDto = await GetOfflineDeviceDto(cachedDeviceDto.Id, lastSeen);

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
  ///   The admission gate reads the connection registry (and, on a miss or mismatch, the device row),
  ///   so a store fault is caught and reported rather than thrown at the caller.
  /// </summary>
  public async Task<HubResult> SendDeviceHeartbeat(AgentHeartbeatRequestDto dto)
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

    // A beat is one shared batch, and the drain writes it in a single pass, so a payload the writer
    // cannot apply would throw for every other device in that batch and take them all with it. The drain
    // retries the same batch once, so it throws twice. Rejecting here costs one malformed report instead
    // of the batch it rode in on. Drives is the only field with this reach, because every other null on
    // this DTO is a column DevicePropertyWriter already declines to overwrite.
    if (dto.Drives is null || dto.Drives.Any(static x => x is null))
    {
      _logger.LogWarning(
        "Rejected heartbeat from connection {ConnectionId} for device {DeviceId}. Its drive collection is " +
        "missing or contains a missing entry.",
        Context.ConnectionId,
        dto.Id);
      return HubResult.Fail(AgentHubRejectionReasons.MalformedHeartbeat, OperationFailureCode.HeartbeatMalformed);
    }

    try
    {
      // The queue coalesces by device, so whoever writes last owns the single pending slot. A connection
      // the agent already gave up keeps its authenticated identity until its own disconnect runs, and
      // without this gate its next beat evicts the live connection's beat, which the drain then has no way
      // to tell from a legitimate one. The drain compares the same value after the save, which covers the
      // beat that was queued while this connection was still current.
      var currentConnection = await _deviceConnectionRegistry.GetConnectionId(dto.Id, Context.ConnectionAborted);
      if (!currentConnection.IsSuccess || currentConnection.Value != Context.ConnectionId)
      {
        // The cache is an accelerator, not the authority. A miss means the row holds no online claim
        // (the read-through factory returns the row's owner, never a bare absence), and a mismatch can
        // be a stale entry, so both cases confirm against the row before deciding. Re-asserting on a
        // miss without checking would resurrect a device the row has offlined; refusing on a mismatch
        // without checking would strand a connection the row still names.
        var rowConnection = await _deviceConnectionRegistry.GetRowConnectionId(dto.Id, Context.ConnectionAborted);
        if (rowConnection.IsSuccess && rowConnection.Value == Context.ConnectionId)
        {
          _logger.LogWarning(
            "Re-asserted the connection registry entry for device {DeviceId} on connection {ConnectionId}. " +
            "The cached owner was absent or stale against the row.",
            dto.Id, Context.ConnectionId);

          await _deviceConnectionRegistry.Set(dto.Id, Context.ConnectionId, Context.ConnectionAborted);
        }
        else if (rowConnection.IsSuccess)
        {
          // The row names a different connection, so this one is a zombie whose beats would evict the
          // live owner's telemetry. Re-handshaking would only let it take the claim back.
          _logger.LogWarning(
            "Rejected heartbeat from connection {ConnectionId} for device {DeviceId}. The device row " +
            "names {CurrentConnectionId} as its connection.",
            Context.ConnectionId,
            dto.Id,
            rowConnection.Value);
          return HubResult.Fail(AgentHubRejectionReasons.ConnectionSuperseded, OperationFailureCode.HeartbeatConnectionSuperseded);
        }
        else
        {
          // The row holds no live claim at all. A handshake is exactly the remedy here, so report the
          // refusal the agent answers by re-authenticating, not the one it must not re-handshake on.
          _logger.LogWarning(
            "Rejected heartbeat from connection {ConnectionId} for device {DeviceId}. The device row " +
            "holds no online claim; a re-handshake will restore it.",
            Context.ConnectionId,
            dto.Id);
          return HubResult.Fail(AgentHubRejectionReasons.NotAuthenticated, OperationFailureCode.HeartbeatNotAuthenticated);
        }
      }

      if (!_heartbeatQueue.TryEnqueue(
            new AgentHeartbeatBatchItem(dto, identity.TenantId, Context.ConnectionId, _timeProvider.GetLocalNow())))
      {
        // The agent reads this result as the server acknowledging the beat, so a beat thrown away on a
        // full queue has to say so. Otherwise the fleet is told its beat landed while LastSeen and the
        // telemetry columns go stale for every device past the cap.
        //
        // No device id in the template. The dedupe key includes the arguments, so naming one here produces
        // a line and a cache entry per device at the moment the server is behind by the whole capacity.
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
  ///   Persists a handshake's full device report, claims the row for this connection, and broadcasts
  ///   the result. Shared by <see cref="AuthenticateAgent"/> and the obsolete shim.
  /// </summary>
  private async Task<HubResult<InternalDtos.DeviceResponseDto>> ApplyDeviceUpdate(
    AuthenticatedAgentUpdate authenticated)
  {
    var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress;
    var connectionContext = new DeviceConnectionContext(
      ConnectionId: Context.ConnectionId,
      RemoteIpAddress: remoteIp,
      LastSeen: _timeProvider.GetLocalNow(),
      IsOnline: true
    );

    var updateResult = _developerOptions.Value.AllowAgentsToSelfBootstrap
      ? await UpdateOrBootstrapDevice(
        authenticated.DeviceDto,
        connectionContext,
        authenticated.NewDevicePublicKey)
      : await UpdateKnownDevice(authenticated.DeviceDto, connectionContext);

    if (!updateResult.IsSuccess)
    {
      return HubResult.Fail<InternalDtos.DeviceResponseDto>(updateResult.Reason);
    }

    var deviceEntity = updateResult.Value;

    // The provider's rule, not a local one. The sink answers this for the same row on every beat, and
    // two rules would let the badge depend on which path broadcast last.
    var isOutdated = await _agentVersionProvider.IsAgentOutdated(deviceEntity.AgentVersion);
    Device = deviceEntity.ToInternalResponseDto(isOutdated);

    await SendDeviceUpdate(deviceEntity.Id, Device);

    return HubResult.Ok(Device);
  }

  /// <summary>
  ///   Decides whether this caller may handshake at all. Unknown devices need self-bootstrap, and a
  ///   known device without a stored key must enroll with an installer key.
  /// </summary>
  private Result CheckAdmission(Guid deviceId, Device? device, bool allowSelfBootstrap)
  {
    if (device is null && !allowSelfBootstrap)
    {
      _logger.LogWarning(
        "Rejecting update from unknown device {DeviceId}. Self-bootstrap is disabled.",
        deviceId);
      return Result.Fail("Unknown device.");
    }

    if (device is not null && string.IsNullOrEmpty(device.PublicKey))
    {
      _logger.LogWarning(
        "Rejecting update from keyless device {DeviceId}. The device must be enrolled with an installer key.",
        deviceId);
      return Result.Fail("Device requires enrollment.");
    }

    return Result.Ok();
  }

  /// <summary>
  ///   Maps the disconnect payload from the stored row. The beat path does not refresh the DTO cached
  ///   on the connection, so mapping the offline broadcast from that cache would republish connect-time
  ///   CPU, memory, and disk as current in the one payload viewers treat as authoritative. Returns null
  ///   when the row is gone, in which case there is nothing to announce.
  /// </summary>
  private async Task<InternalDtos.DeviceResponseDto?> GetOfflineDeviceDto(
    Guid deviceId,
    DateTimeOffset lastSeen)
  {
    var deviceEntity = await _appDb.Devices
      .IgnoreQueryFilters()
      .AsNoTracking()
      .Include(x => x.Tags)
      .FirstOrDefaultAsync(x => x.Id == deviceId);

    if (deviceEntity is null)
    {
      return null;
    }

    // MarkDeviceOffline committed before this read. If a new handshake won the row in that window the
    // device is back online under a different connection, and its own handshake already broadcast that;
    // pushing offline here would contradict it on the viewer's device-access page.
    if (deviceEntity.IsOnline)
    {
      return null;
    }

    var isOutdated = await _agentVersionProvider.IsAgentOutdated(deviceEntity.AgentVersion);

    return deviceEntity.ToInternalResponseDto(isOutdated) with
    {
      IsOnline = false,
      ConnectionId = string.Empty,
      LastSeen = lastSeen
    };
  }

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
  ///   Safely processes a streaming request by writing from an agent's ChannelReader to a signaler.
  ///   Automatically drains the channel on any error or cancellation to prevent SignalR connection breaks.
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

  /// <summary>
  ///   A known device's tenant is immutable, so the row wins over the caller-supplied value. An
  ///   unassigned device takes the server's single tenant under self-bootstrap, never the caller's.
  /// </summary>
  private async Task<Result<DeviceUpdateRequestDto>> ResolveTenant(
    DeviceUpdateRequestDto agentDto,
    Device? device,
    bool allowSelfBootstrap)
  {
    if (device is not null && device.TenantId != Guid.Empty)
    {
      return Result.Ok(agentDto with { TenantId = device.TenantId });
    }

    // Developer-only self-bootstrap. Take the tenant from the server, never the caller, and
    // require exactly one tenant. Multi-tenant servers must use installer keys.
    if (allowSelfBootstrap)
    {
      var tenants = await _appDb.Tenants
        .OrderByDescending(x => x.CreatedAt)
        .Take(2)
        .ToListAsync();

      if (tenants.Count == 0)
      {
        return Result.Fail<DeviceUpdateRequestDto>("No tenants found.");
      }

      if (tenants.Count > 1)
      {
        return Result.Fail<DeviceUpdateRequestDto>(
          "Self-bootstrap is only allowed on single-tenant servers. Use an installer key instead.");
      }

      agentDto = agentDto with { TenantId = tenants[0].Id };
    }

    if (agentDto.TenantId == Guid.Empty)
    {
      return Result.Fail<DeviceUpdateRequestDto>("Invalid tenant ID.");
    }

    // Only a device that is being created, or one whose tenant has not been assigned yet, needs this
    // check. For every other device the tenant came from the row itself.
    if (device is null || device.TenantId == Guid.Empty)
    {
      if (!await _appDb.Tenants.AnyAsync(x => x.Id == agentDto.TenantId))
      {
        return Result.Fail<DeviceUpdateRequestDto>("Invalid tenant ID.");
      }
    }

    return Result.Ok(agentDto);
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
        await _scriptCatchUp.RunMissedForDevice(deviceId, tenantId, CancellationToken.None);
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Script catch-up failed for device {DeviceId}.", deviceId);
      }
    });
  }

  /// <summary>
  /// Updates a device that is already enrolled with a stored public key. The stored key is
  /// never replaced.
  /// </summary>
  private async Task<HubResult<Device>> UpdateKnownDevice(
    DeviceUpdateRequestDto agentDto,
    DeviceConnectionContext context)
  {
    var updateResult = await _deviceManager.UpdateDevice(agentDto, context);
    if (updateResult.IsSuccess)
    {
      return HubResult.Ok(updateResult.Value);
    }

    return HubResult.Fail<Device>(updateResult.Reason);
  }

  /// <summary>
  /// Creates a device the server has never seen, or updates a known one. Developer-only, reached
  /// only when self-bootstrap is enabled. A non-null key is adopted here and nowhere else.
  /// </summary>
  private async Task<HubResult<Device>> UpdateOrBootstrapDevice(
    DeviceUpdateRequestDto agentDto,
    DeviceConnectionContext context,
    string? newDevicePublicKey)
  {
    var updated = await _deviceManager.AddOrUpdate(agentDto, context, publicKeyBase64: newDevicePublicKey);
    return HubResult.Ok(updated);
  }

  /// <summary>
  ///   Verifies the handshake signature and the clock skew. Returns the caller key to adopt, or null
  ///   when the stored key stays. Trust only the key stored for a known device. A caller-supplied key
  ///   is accepted for a never-seen device, or as a dev re-adoption when self-bootstrap is enabled.
  /// </summary>
  private Result<string?> VerifySignature(
    SignedDto<DeviceUpdateRequestDto> signedDto,
    Device? device,
    bool allowSelfBootstrap)
  {
    var agentDto = signedDto.Dto;
    var storedPublicKey = device?.PublicKey;
    var publicKeyBase64 = !string.IsNullOrEmpty(storedPublicKey)
      ? storedPublicKey
      : signedDto.PublicKey;

    var keyValidationResult = _keyProvider.ValidatePublicKeyBase64(publicKeyBase64);
    if (!keyValidationResult.IsSuccess)
    {
      _logger.LogWarning(
        "Public key validation failed for device {DeviceId}: {Reason}",
        agentDto.Id,
        keyValidationResult.Reason);
      return Result.Fail<string?>(keyValidationResult.Reason);
    }

    var verified = _keyProvider.Verify(signedDto, keyValidationResult.Value);
    var keyToAdopt = verified && device is null ? publicKeyBase64 : null;

    // A dev machine can lose its persisted private key while its device row survives, leaving a
    // known id signing with a new key. Self-bootstrap already trusts unknown callers, so under the
    // same flag accept a caller key that verifies and replace the stored one.
    if (!verified &&
      allowSelfBootstrap &&
      device is not null &&
      !string.IsNullOrEmpty(signedDto.PublicKey))
    {
      var callerKeyResult = _keyProvider.ValidatePublicKeyBase64(signedDto.PublicKey);
      if (callerKeyResult.IsSuccess && _keyProvider.Verify(signedDto, callerKeyResult.Value))
      {
        verified = true;
        keyToAdopt = signedDto.PublicKey;

        _logger.LogWarning(
          "Re-adopting the caller-supplied key for device {DeviceId}. The stored key did not verify " +
          "and self-bootstrap is enabled.",
          agentDto.Id);
      }
    }

    if (!verified)
    {
      _logger.LogWarning(
        "Signature verification failed. Device Id: {DeviceId}. Device Name: {DeviceName}",
        agentDto.Id,
        agentDto.Name);
      return Result.Fail<string?>("Signature verification failed.");
    }

    // Disabled when AgentClockSkewTolerance is null.
    var clockSkew = _appOptions.Value.AgentClockSkewTolerance;
    if (clockSkew.HasValue && !_keyProvider.VerifyTimestamp(signedDto, clockSkew.Value))
    {
      _logger.LogWarning(
        "Timestamp expired for device {DeviceId}. " +
        "Are system clocks synchronized on both the server and the device?",
        agentDto.Id);
      return Result.Fail<string?>("Timestamp expired.");
    }

    return Result.Ok(keyToAdopt);
  }
}
