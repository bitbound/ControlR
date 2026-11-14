using ControlR.Libraries.DataRedaction;

namespace ControlR.Web.Server.Options;

/// <summary>
/// Options for the Redis connection this server uses for state that has to survive beyond one
/// process. When the section is absent or <see cref="Enabled"/> is false, nothing Redis related is
/// registered and the server runs without it.
/// </summary>
/// <remarks>
/// <para>
/// There is deliberately no deployment or instance prefix here. StackExchange.Redis 3.4 dropped the
/// <c>instanceName</c> connection keyword, so a prefix has to be part of every key the server writes
/// rather than a setting on the connection. Whatever writes the first keys owns that prefix, and it
/// has to build keys through something that requires a tenant id, so that a caller which forgot to
/// supply one cannot produce a key that reads another tenant's data.
/// </para>
/// <para>
/// The server forces the <c>abortConnect</c>, <c>connectTimeout</c>, <c>connectRetry</c>, and
/// <c>asyncTimeout</c> keywords, so values for them in the connection string are replaced. The
/// timeouts are held at or under the one second budget of the <c>redis</c> health probe, which
/// keeps a down or slow Redis from spending the whole /health request timeout.
/// </para>
/// <para>
/// Enabling this does not make the server safe to run behind two nodes. The per-process hub stream
/// store, assist session cache, and device connection registry still have to move (#428, #429,
/// #432), and startup marks every device and user offline through <c>SetAllDevicesOffline</c> and
/// <c>SetAllUsersOffline</c>, so a second node would undo the first one's view of the fleet.
/// </para>
/// </remarks>
public class RedisOptions
{
  public const string SectionKey = "RedisOptions";

  /// <summary>
  /// The StackExchange.Redis connection string, for example <c>redis:6379,password=secret,ssl=true</c>.
  /// Required when <see cref="Enabled"/> is true.
  /// </summary>
  [ProtectedDataClassification]
  public string? ConnectionString { get; init; }

  /// <summary>
  /// When true, registers the connection multiplexer and the <c>redis</c> health check.
  /// When false, neither is registered and the server starts with no Redis present.
  /// </summary>
  public bool Enabled { get; init; }
}
