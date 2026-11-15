namespace ControlR.Libraries.Api.Contracts.Constants;

/// <summary>
///   The reasons the agent hub refuses a heartbeat. The agent branches on these to decide whether a
///   re-handshake can help, so they are part of the hub contract rather than log text.
/// </summary>
public static class AgentHubRejectionReasons
{
  /// <summary>
  ///   Another connection holds the device's claim, so this one is a zombie whose beats would evict the
  ///   live connection's pending telemetry. Re-handshaking would only let the zombie take the claim back,
  ///   so the agent must not.
  /// </summary>
  public const string ConnectionSuperseded = "Another connection now owns this device.";

  /// <summary>
  ///   The beat names a device other than the one the connection authenticated as, which happens after the
  ///   handshake assigns a new device id. Re-handshaking clears it.
  /// </summary>
  public const string DeviceMismatch = "The device does not match the authenticated connection.";

  /// <summary>
  ///   The payload cannot be persisted, so the beat was discarded. Nothing a handshake changes affects
  ///   what the agent reported, so the agent must not pay for one.
  /// </summary>
  public const string MalformedHeartbeat = "The heartbeat payload is not usable.";

  /// <summary>
  ///   The connection never completed the handshake. Re-handshaking clears it.
  /// </summary>
  public const string NotAuthenticated = "The connection has not authenticated.";

  /// <summary>
  ///   The server's heartbeat queue is full. The beat was discarded, but re-handshaking cannot clear a
  ///   server-side backlog, so the agent must not pay for one.
  /// </summary>
  public const string ServerSaturated = "The server is not keeping up with heartbeats.";
}
