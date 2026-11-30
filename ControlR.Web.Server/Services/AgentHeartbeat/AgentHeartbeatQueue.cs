using System.Collections.Concurrent;

namespace ControlR.Web.Server.Services.AgentHeartbeat;

public interface IAgentHeartbeatQueue
{
  int Count { get; }

  /// <summary>
  ///   Beats discarded because the queue was at capacity.
  /// </summary>
  long DroppedCount { get; }

  /// <summary>
  ///   Removes and returns up to <paramref name="maxItems"/> beats, oldest first.
  /// </summary>
  List<AgentHeartbeatBatchItem> DequeueBatch(int maxItems);

  /// <summary>
  ///   Queues a beat. Returns false when the queue is at capacity and the beat was dropped.
  /// </summary>
  bool TryEnqueue(AgentHeartbeatBatchItem item);

  /// <summary>
  ///   Wakes when something has been enqueued since the last wait.
  /// </summary>
  Task WaitForEnqueue(CancellationToken cancellationToken);
}

/// <summary>
///   Arrival-order buffer between agent beats and the database, so one drain writes many beats in one
///   round trip.
/// </summary>
/// <remarks>
///   Node-local, which <c>controlr-server-state.md</c> otherwise forbids for new in-process state. It is
///   allowed here because a beat only arrives on the node holding that agent's connection, the database
///   stays authoritative, and a dropped beat costs one stale metric until the next beat.
/// </remarks>
public class AgentHeartbeatQueue(int capacity = AgentHeartbeatQueue.DefaultCapacity) : IAgentHeartbeatQueue
{
  public const int DefaultCapacity = 50_000;

  private readonly int _capacity = capacity;
  private readonly AutoResetEventAsync _enqueueSignal = new(false);
  private readonly ConcurrentQueue<AgentHeartbeatBatchItem> _items = [];
  private long _droppedCount;
  private int _size;

  public int Count => Volatile.Read(ref _size);

  public long DroppedCount => Interlocked.Read(ref _droppedCount);

  public List<AgentHeartbeatBatchItem> DequeueBatch(int maxItems)
  {
    var batch = new List<AgentHeartbeatBatchItem>(Math.Min(maxItems, 256));

    while (batch.Count < maxItems && _items.TryDequeue(out var item))
    {
      Interlocked.Decrement(ref _size);
      batch.Add(item);
    }

    return batch;
  }

  public bool TryEnqueue(AgentHeartbeatBatchItem item)
  {
    // The slot is reserved before the insert. Testing the count then adding lets two producers each
    // see room, so Count would understate the real entry count.
    if (Interlocked.Increment(ref _size) > _capacity)
    {
      Interlocked.Decrement(ref _size);
      Interlocked.Increment(ref _droppedCount);
      return false;
    }

    _items.Enqueue(item);
    _enqueueSignal.Set();
    return true;
  }

  public async Task WaitForEnqueue(CancellationToken cancellationToken)
  {
    await _enqueueSignal.Wait(cancellationToken);
  }
}
