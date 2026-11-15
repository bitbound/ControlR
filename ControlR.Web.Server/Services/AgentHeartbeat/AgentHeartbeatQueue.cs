using System.Collections.Concurrent;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Web.Server.Services.AgentHeartbeat;

/// <summary>
///   One device's newest pending beat, plus the server-side facts a beat no longer carries itself.
/// </summary>
/// <param name="Dto">The telemetry the agent reported.</param>
/// <param name="TenantId">Resolved by the handshake, never by the beat.</param>
/// <param name="ConnectionId">
///   The connection the beat arrived on. A drain compares it against the connection registry so a beat
///   queued before a disconnect cannot broadcast the device as online afterwards.
/// </param>
/// <param name="LastSeen">
///   Captured when the beat arrived, not when it is written, or queue depth corrupts it.
/// </param>
public readonly record struct AgentHeartbeatBatchItem(
  AgentHeartbeatRequestDto Dto,
  Guid TenantId,
  string ConnectionId,
  DateTimeOffset LastSeen);

public interface IAgentHeartbeatQueue
{
  int Count { get; }

  /// <summary>
  ///   Beats discarded because the queue was at capacity.
  /// </summary>
  long DroppedCount { get; }

  /// <summary>
  ///   Removes and returns up to <paramref name="maxItems"/> devices, newest beat per device only.
  /// </summary>
  List<AgentHeartbeatBatchItem> DequeueBatch(int maxItems);

  /// <summary>
  ///   Queues a beat, replacing any older one for the same device. Keyed by <c>item.Dto.Id</c>.
  ///   Returns false when the beat was discarded because the queue is at capacity, which the caller
  ///   has to report rather than accept.
  /// </summary>
  bool TryEnqueue(AgentHeartbeatBatchItem item);

  /// <summary>
  ///   Wakes when something has been enqueued since the last wait.
  /// </summary>
  Task WaitForEnqueue(CancellationToken cancellationToken);
}

/// <summary>
///   Coalescing buffer between agent beats and the database. Holds at most one entry per device, so a
///   backlog costs one slot per device rather than one per beat, and a device that beats twice inside
///   one drain window is written once.
/// </summary>
/// <remarks>
///   Node-local, which <c>controlr-server-state.md</c> otherwise forbids for new in-process state.
///   Accepted because a beat only ever arrives on the node that already holds that agent's connection,
///   Postgres stays authoritative, and a dropped beat costs a stale metric until the next beat.
/// </remarks>
public class AgentHeartbeatQueue(int capacity = AgentHeartbeatQueue.DefaultCapacity) : IAgentHeartbeatQueue
{
  public const int DefaultCapacity = 50_000;

  private readonly int _capacity = capacity;
  private readonly AutoResetEventAsync _enqueueSignal = new(false);
  private readonly ConcurrentDictionary<Guid, AgentHeartbeatBatchItem> _items = [];
  private long _droppedCount;
  private int _size;

  public int Count => Volatile.Read(ref _size);

  public long DroppedCount => Interlocked.Read(ref _droppedCount);

  public List<AgentHeartbeatBatchItem> DequeueBatch(int maxItems)
  {
    // Enumeration, not Keys. Keys takes every internal table lock and allocates an array of every
    // pending key, which is 400 KB at capacity, to feed a batch this loop usually fills in a fraction.
    var batch = new List<AgentHeartbeatBatchItem>(Math.Min(maxItems, 256));

    foreach (var entry in _items)
    {
      if (batch.Count >= maxItems)
      {
        break;
      }

      // Only the winner of the removal takes the item, so two drains cannot write the same beat twice.
      if (_items.TryRemove(entry.Key, out var item))
      {
        Interlocked.Decrement(ref _size);
        batch.Add(item);
      }
    }

    return batch;
  }

  public bool TryEnqueue(AgentHeartbeatBatchItem item)
  {
    // Latest write wins. A beat arriving mid-drain is either folded into that drain or held for the
    // next one, and both are correct.
    //
    // The replace is attempted before the capacity gate, because folding into a slot this device
    // already holds costs nothing.
    while (true)
    {
      if (_items.TryGetValue(item.Dto.Id, out var pending) &&
          _items.TryUpdate(item.Dto.Id, item, pending))
      {
        break;
      }

      // The slot is reserved before the insert rather than credited after it. Testing the count and then
      // adding lets two producers for different devices each see room and both add, so Count would sit
      // below the real entry count and stop being the bound this memory relies on. A producer that loses
      // the insert gives its reservation back and loops, where the replace above folds its beat into the
      // entry the winner created at no cost. Count can briefly lead the entry count, which only ever
      // drops a beat early, never late.
      if (Interlocked.Increment(ref _size) > _capacity)
      {
        Interlocked.Decrement(ref _size);
        Interlocked.Increment(ref _droppedCount);
        return false;
      }

      if (_items.TryAdd(item.Dto.Id, item))
      {
        break;
      }

      Interlocked.Decrement(ref _size);
    }

    _enqueueSignal.Set();
    return true;
  }

  public async Task WaitForEnqueue(CancellationToken cancellationToken)
  {
    await _enqueueSignal.Wait(cancellationToken);
  }
}
