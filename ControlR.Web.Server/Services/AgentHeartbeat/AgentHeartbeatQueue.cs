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
  ///   Queues a beat. Returns false when it was discarded because the queue is at capacity, which the
  ///   caller has to report rather than accept.
  /// </summary>
  bool TryEnqueue(AgentHeartbeatBatchItem item);

  /// <summary>
  ///   Wakes when something has been enqueued since the last wait.
  /// </summary>
  Task WaitForEnqueue(CancellationToken cancellationToken);
}

/// <summary>
///   Arrival-order buffer between agent beats and the database, so a drain writes many beats in one
///   round trip instead of one each.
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
    // The slot is reserved before the insert rather than credited after it. Testing the count and then
    // adding lets two producers each see room and both add, so Count would sit below the real entry
    // count and stop being the bound this memory relies on.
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
