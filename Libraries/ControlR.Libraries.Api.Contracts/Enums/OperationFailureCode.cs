using System.Text.Json.Serialization;

namespace ControlR.Libraries.Api.Contracts.Enums;

/// <summary>
/// A machine-readable label for why an operation failed on the device, carried on
/// <see cref="Dtos.HubResult" /> so the server can act on the reason instead of parsing the message.
/// </summary>
/// <remarks>
/// Values are explicitly numbered with gaps so new members can be inserted without changing existing
/// MessagePack wire values. The JSON name is the kebab-case <see cref="JsonStringEnumMemberNameAttribute" /> value.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OperationFailureCode
{
  /// <summary>
  /// No code was supplied, such as a refusal from an agent predating this field.
  /// </summary>
  [JsonStringEnumMemberName("unknown")]
  Unknown = 0,

  /// <summary>
  /// The target path does not exist.
  /// </summary>
  [JsonStringEnumMemberName("not-found")]
  NotFound = 10,

  /// <summary>
  /// A resource with the requested name already exists.
  /// </summary>
  [JsonStringEnumMemberName("already-exists")]
  AlreadyExists = 20,

  /// <summary>
  /// The device refused the operation for a permission reason.
  /// </summary>
  [JsonStringEnumMemberName("permission-denied")]
  PermissionDenied = 30,

  /// <summary>
  /// The input was rejected on the device before it could be attempted.
  /// </summary>
  [JsonStringEnumMemberName("invalid-input")]
  InvalidInput = 40,

  /// <summary>
  /// The operation reached the device and failed there (I/O, resource, or an unexpected device error).
  /// </summary>
  [JsonStringEnumMemberName("device-failure")]
  DeviceFailure = 50,
  /// <summary>
  /// The device holds the target open, such as a file in use by another process.
  /// </summary>
  [JsonStringEnumMemberName("device-busy")]
  DeviceBusy = 55,
  /// <summary>
  /// The device is not connected. Server-supplied, since an agent cannot report its own disconnection.
  /// </summary>
  [JsonStringEnumMemberName("device-offline")]
  DeviceOffline = 60,

  /// <summary>
  /// The connection never completed the heartbeat handshake. A re-handshake clears it.
  /// </summary>
  [JsonStringEnumMemberName("heartbeat-not-authenticated")]
  HeartbeatNotAuthenticated = 70,

  /// <summary>
  /// The beat names a device other than the one the connection authenticated as. A re-handshake clears it.
  /// </summary>
  [JsonStringEnumMemberName("heartbeat-device-mismatch")]
  HeartbeatDeviceMismatch = 80,

  /// <summary>
  /// Another connection owns the device, so this one is a zombie. A re-handshake must not be attempted.
  /// </summary>
  [JsonStringEnumMemberName("heartbeat-connection-superseded")]
  HeartbeatConnectionSuperseded = 90,

  /// <summary>
  /// The heartbeat payload cannot be persisted. A re-handshake does not help.
  /// </summary>
  [JsonStringEnumMemberName("heartbeat-malformed")]
  HeartbeatMalformed = 100,

  /// <summary>
  /// The server's heartbeat queue is full. A re-handshake does not help.
  /// </summary>
  [JsonStringEnumMemberName("heartbeat-server-saturated")]
  HeartbeatServerSaturated = 110,
}
