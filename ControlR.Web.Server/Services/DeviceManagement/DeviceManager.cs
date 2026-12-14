using System.Net.Sockets;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
/// Manages device entities in the database.
/// </summary>
public interface IDeviceManager
{
  /// <summary>
  /// Adds a new device or updates an existing device based on the provided DTO.
  /// </summary>
  /// <param name="deviceDto">The data transfer object containing device details.</param>
  /// <param name="context">The context information regarding the device's connection.</param>
  /// <param name="tagIds">Tag ids to set; null = leave unchanged, empty = clear.</param>
  /// <param name="publicKeyBase64">The agent's public key to store; null = leave unchanged.</param>
  /// <param name="customerId">Customer to assign; null = leave unchanged.</param>
  /// <param name="installerKeyId">Installer key that authorized the enrollment; null = leave unchanged.</param>
  /// <returns>The added or updated <see cref="Device"/> entity.</returns>
  Task<Device> AddOrUpdate(DeviceUpdateRequestDto deviceDto, DeviceConnectionContext context, IReadOnlyList<Guid>? tagIds = null, string? publicKeyBase64 = null, Guid? customerId = null, Guid? installerKeyId = null);

  /// <summary>
  /// Adds or updates a device on the supplied context and saves it, leaving the connection registry
  /// untouched. The caller owns the context and may have a transaction open on it.
  /// </summary>
  /// <param name="db">The context to read and write through.</param>
  /// <param name="deviceDto">The data transfer object containing device details.</param>
  /// <param name="context">The context information regarding the device's connection.</param>
  /// <param name="tagIds">Tag ids to set; null = leave unchanged, empty = clear.</param>
  /// <param name="publicKeyBase64">The agent's public key to store; null = leave unchanged.</param>
  /// <param name="customerId">Customer to assign; null = leave unchanged.</param>
  /// <param name="installerKeyId">Installer key that authorized the enrollment; null = leave unchanged.</param>
  /// <param name="cancellationToken">Cancels the write.</param>
  /// <returns>The added or updated <see cref="Device"/> entity.</returns>
  Task<Device> AddOrUpdateOnContext(
    AppDb db,
    DeviceUpdateRequestDto deviceDto,
    DeviceConnectionContext context,
    IReadOnlyList<Guid>? tagIds = null,
    string? publicKeyBase64 = null,
    Guid? customerId = null,
    Guid? installerKeyId = null,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Marks a specific device as offline, but only while the given connection still owns the row.
  /// </summary>
  /// <param name="deviceId">The unique identifier of the device to mark offline.</param>
  /// <param name="expectedConnectionId">
  ///   The connection id the row is expected to still carry. A dropping connection passes its own; a
  ///   caller acting on the device's behalf passes the value it just read from the row.
  /// </param>
  /// <param name="lastSeen">The timestamp indicating when the device was last seen.</param>
  /// <param name="cancellationToken">Cancels the write.</param>
  /// <returns>
  ///   A <see cref="Result"/> reporting success when this call took the row offline. A failure is an
  ///   ordinary outcome, meaning the row is gone or another connection has claimed it since.
  /// </returns>
  Task<Result> MarkDeviceOffline(Guid deviceId, string expectedConnectionId, DateTimeOffset lastSeen, CancellationToken cancellationToken = default);

  /// <summary>
  /// Claims or releases the connection registry entry for a device row that has already been saved.
  /// </summary>
  /// <param name="db">The context to read the saved row through.</param>
  /// <param name="device">The saved device entity.</param>
  /// <param name="context">The connection context the row was saved with.</param>
  Task PublishConnectionState(AppDb db, Device device, DeviceConnectionContext context);

  /// <summary>
  /// Updates an existing device with the details the agent reported.
  /// </summary>
  /// <param name="deviceDto">The data transfer object containing updated device details.</param>
  /// <param name="context">The context information regarding the device's connection.</param>
  /// <returns>
  ///   A <see cref="Result{Device}"/> containing the updated device if successful,
  ///   or a failure result if the device does not exist.
  /// </returns>
  Task<Result<Device>> UpdateDevice(DeviceUpdateRequestDto deviceDto, DeviceConnectionContext context);
}

public class DeviceManager(
  AppDb appDb,
  IDeviceConnectionRegistry deviceConnectionRegistry,
  ILogger<DeviceManager> logger) : IDeviceManager
{
  private readonly AppDb _appDb = appDb;
  private readonly IDeviceConnectionRegistry _deviceConnectionRegistry = deviceConnectionRegistry;
  private readonly ILogger<DeviceManager> _logger = logger;

  public async Task<Device> AddOrUpdate(DeviceUpdateRequestDto deviceDto, DeviceConnectionContext context, IReadOnlyList<Guid>? tagIds = null, string? publicKeyBase64 = null, Guid? customerId = null, Guid? installerKeyId = null)
  {
    var entity = await AddOrUpdateOnContext(_appDb, deviceDto, context, tagIds, publicKeyBase64, customerId, installerKeyId);

    await PublishConnectionState(_appDb, entity, context);

    return entity;
  }

  public async Task<Device> AddOrUpdateOnContext(
    AppDb db,
    DeviceUpdateRequestDto deviceDto,
    DeviceConnectionContext context,
    IReadOnlyList<Guid>? tagIds = null,
    string? publicKeyBase64 = null,
    Guid? customerId = null,
    Guid? installerKeyId = null,
    CancellationToken cancellationToken = default)
  {
    var entity = await db.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.Id == deviceDto.Id, cancellationToken);

    // Unchanged, not Modified. Snapshot tracking then narrows the UPDATE to the columns that differ, so the
    // beat cannot rewrite Alias, CustomerId, or DeviceGroupId from the values it happened to read.
    var entityState = entity is null
      ? EntityState.Added
      : EntityState.Unchanged;

    // A device proposes its own id at enrollment, so a new row takes the reported key.
    entity ??= new Device { Id = deviceDto.Id };

    await UpdateDeviceEntity(db, entity, deviceDto, context, entityState, tagIds, publicKeyBase64, customerId, installerKeyId, cancellationToken);

    return entity;
  }

  public async Task<Result> MarkDeviceOffline(Guid deviceId, string expectedConnectionId, DateTimeOffset lastSeen, CancellationToken cancellationToken)
  {
    // Conditional in SQL. Reading the row and then writing it unconditionally is the race: a handshake
    // that lands in between is clobbered, leaving an agent that is connected stored as offline.
    // The fallback for non-relational providers keeps the predicate but is not atomic, which is fine
    // because only the relational provider is ever a real deployment.
    var rowsAffected = await _appDb.Devices
      .IgnoreQueryFilters()
      .Where(x => x.Id == deviceId && x.ConnectionId == expectedConnectionId)
      .ExecuteUpdateCompat(
        _appDb,
        query => query.ExecuteUpdateAsync(setters => setters
          .SetProperty(x => x.IsOnline, false)
          .SetProperty(x => x.LastSeen, lastSeen)
          .SetProperty(x => x.ConnectionId, string.Empty), cancellationToken),
        entity =>
        {
          entity.IsOnline = false;
          entity.LastSeen = lastSeen;
          entity.ConnectionId = string.Empty;
        },
        cancellationToken);

    // ExecuteUpdate bypasses the change tracker, so a Device this scope already tracks would keep
    // IsOnline=true and the old ConnectionId, and a later SaveChanges in the same scope would write
    // them back and undo the offline update. Drop the stale snapshot so that cannot happen.
    var tracked = _appDb.ChangeTracker.Entries<Device>()
      .FirstOrDefault(x => x.Entity.Id == deviceId);
    if (tracked is not null)
    {
      tracked.State = EntityState.Detached;
    }

    // Key-value removal, so a stale disconnect cannot evict the entry of an agent that has already
    // reconnected. Run it even when the row was not ours, because this connection is gone either way.
    await _deviceConnectionRegistry.Remove(deviceId, expectedConnectionId, CancellationToken.None);

    return rowsAffected == 1
      ? Result.Ok()
      : Result.Fail("Device is gone or is no longer held by this connection.");
  }

  public async Task PublishConnectionState(AppDb db, Device device, DeviceConnectionContext context)
  {
    // Claiming above the save left a window where a failed save stranded a registry entry naming a
    // connection that never won the row, and that connection can never release it. A failed handshake
    // caches no Device, and MarkDeviceOffline only reaches its release behind that Device check.
    //
    // Two handshakes for one device can both commit, and the earlier winner can resume and publish
    // its claim after the takeover already cached the newer one. Publish only while the row still
    // names this connection, so a descheduled loser cannot poison the cache over the winner.
    if (context.IsOnline && !string.IsNullOrWhiteSpace(context.ConnectionId))
    {
      var currentOwner = await db.Devices
        .IgnoreQueryFilters()
        .AsNoTracking()
        .Where(x => x.Id == device.Id)
        .Select(x => x.ConnectionId)
        .FirstOrDefaultAsync();

      if (currentOwner == context.ConnectionId)
      {
        await _deviceConnectionRegistry.Set(device.Id, context.ConnectionId);
      }
    }
    else if (!context.IsOnline)
    {
      // Keyed overload, so this releases the claim only while this connection still holds it.
      await _deviceConnectionRegistry.Remove(device.Id, context.ConnectionId);
    }
  }

  public async Task<Result<Device>> UpdateDevice(DeviceUpdateRequestDto deviceDto, DeviceConnectionContext context)
  {
    var entity = await _appDb.Devices
      .IgnoreQueryFilters()
      .FirstOrDefaultAsync(x => x.Id == deviceDto.Id);

    if (entity is null)
    {
      return Result.Fail<Device>("Device does not exist in the database.");
    }

    if (entity.TenantId != Guid.Empty && entity.TenantId != deviceDto.TenantId)
    {
      return Result.Fail<Device>("Device belongs to a different tenant.");
    }

    await UpdateDeviceEntity(_appDb, entity, deviceDto, context, EntityState.Unchanged);
    await PublishConnectionState(_appDb, entity, context);

    return Result.Ok(entity);
  }

  private async Task UpdateDeviceEntity(
    AppDb db,
    Device entity,
    DeviceUpdateRequestDto deviceDto,
    DeviceConnectionContext context,
    EntityState entityState,
    IReadOnlyList<Guid>? tagIds = null,
    string? publicKeyBase64 = null,
    Guid? customerId = null,
    Guid? installerKeyId = null,
    CancellationToken cancellationToken = default)
  {
    var entry = db.Entry(entity);

    // Every caller of this method turns the returned entity into a response DTO, and
    // ToInternalResponseDto reads Tags to fill TagIds, so the collection has to be loaded. The tenant
    // navigation is read by nothing.
    await entry.Collection(x => x.Tags!).LoadAsync(cancellationToken);

    // A device's tenant is immutable once assigned. Reject any attempt to re-home an
    // existing device into a different tenant.
    if (entity.TenantId != Guid.Empty && entity.TenantId != deviceDto.TenantId)
    {
      throw new InvalidOperationException(
        $"Device {deviceDto.Id} belongs to tenant {entity.TenantId} and cannot be moved to tenant {deviceDto.TenantId}.");
    }

    entry.State = entityState;

    DevicePropertyWriter.ApplyDto(entity, deviceDto);

    entity.TenantId = deviceDto.TenantId;
    if (tagIds is not null)
    {
      // Registration runs on an unfiltered context, so the tenant boundary is explicit here.
      // Ids outside the device's tenant are dropped, the same as unknown ids.
      entity.Tags = await db.Tags
        .Where(x => tagIds.Contains(x.Id) && x.TenantId == entity.TenantId)
        .ToListAsync(cancellationToken);
    }

    if (customerId is not null)
    {
      var customerTenantId = await db.Customers
        .IgnoreQueryFilters()
        .Where(x => x.Id == customerId.Value)
        .Select(x => (Guid?)x.TenantId)
        .FirstOrDefaultAsync(cancellationToken) ?? 
          throw new InvalidOperationException($"Customer {customerId} does not exist.");

      if (customerTenantId != entity.TenantId)
      {
        throw new InvalidOperationException(
          $"Customer {customerId} does not belong to the device's tenant {entity.TenantId}.");
      }

      entity.CustomerId = customerId;
    }

    // A re-install under a new key re-points the row, so revocation reaches the key the agent
    // actually runs under now.
    if (installerKeyId is not null)
    {
      entity.AgentInstallerKeyId = installerKeyId;
    }

    entity.ConnectionId = context.ConnectionId;
    entity.IsOnline = context.IsOnline;
    entity.LastSeen = context.LastSeen;

    if (context.RemoteIpAddress is not null)
    {
      if (context.RemoteIpAddress.AddressFamily == AddressFamily.InterNetworkV6)
      {
        entity.PublicIpV6 = context.RemoteIpAddress.ToString();
      }
      else if (context.RemoteIpAddress.AddressFamily == AddressFamily.InterNetwork)
      {
        entity.PublicIpV4 = context.RemoteIpAddress.ToString();
      }
      else
      {
        _logger.LogWarning("Unsupported IP address family: {AddressFamily}", context.RemoteIpAddress.AddressFamily);
      }
    }

    // Adopt the verified public key if one was provided.
    if (!string.IsNullOrEmpty(publicKeyBase64))
    {
      entity.PublicKey = publicKeyBase64;
    }

    await db.SaveChangesAsync(cancellationToken);
  }
}