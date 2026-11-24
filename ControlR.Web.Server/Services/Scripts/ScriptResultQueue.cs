using System.Collections.Concurrent;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;

namespace ControlR.Web.Server.Services.Scripts;

public interface IScriptResultQueue
{
  int Count { get; }

  /// <summary>
  ///   Results refused because the queue was at its budget. The intake turns each into a retryable
  ///   response, so unlike a beat these are not lost; the agent uploads again.
  /// </summary>
  long DroppedCount { get; }

  List<ScriptResultBatchItem> DequeueBatch(int maxItems);

  /// <summary>
  ///   Queues a result, replacing any older one for the same run and device so a retry does not pile up.
  ///   Returns false when the queue is at its budget, which the caller reports as retryable rather than
  ///   accepting the result it cannot hold.
  /// </summary>
  bool TryEnqueue(ScriptResultBatchItem item);

  Task WaitForEnqueue(CancellationToken cancellationToken);
}

/// <summary>
///   Write-behind buffer between result intake and the database. It exists only so a fleet finishing the
///   same script together costs one batched write rather than a round trip per result.
/// </summary>
/// <remarks>
///   Node-local, which <c>controlr-server-state.md</c> otherwise forbids for new in-process state.
///   Accepted because this is a transient buffer, not a lookup: Postgres stays authoritative, any node
///   can drain it, and a full queue becomes a retryable response rather than a loss. Unlike the heartbeat
///   queue it is bounded by memory as well as count, because a result carries output text rather than a
///   small telemetry payload.
/// </remarks>
public class ScriptResultQueue(long maxBytes = ScriptResultQueue.MaxBytes, int maxItems = ScriptResultQueue.MaxItems) : IScriptResultQueue
{
  public const long MaxBytes = 256L * 1024 * 1024;
  public const int MaxItems = 50_000;

  private readonly AutoResetEventAsync _enqueueSignal = new(false);
  private readonly ConcurrentDictionary<(Guid RunId, Guid DeviceId), ScriptResultBatchItem> _items = [];

  private long _bytes;
  private long _droppedCount;
  private int _size;

  public int Count => Volatile.Read(ref _size);
  public long DroppedCount => Interlocked.Read(ref _droppedCount);

  public List<ScriptResultBatchItem> DequeueBatch(int maxItems)
  {
    var batch = new List<ScriptResultBatchItem>(Math.Min(maxItems, 256));

    foreach (var entry in _items)
    {
      if (batch.Count >= maxItems)
      {
        break;
      }

      if (_items.TryRemove(entry.Key, out var item))
      {
        Interlocked.Decrement(ref _size);
        Interlocked.Add(ref _bytes, -EstimateSize(item.Dto));
        batch.Add(item);
      }
    }

    return batch;
  }

  public bool TryEnqueue(ScriptResultBatchItem item)
  {
    var key = (item.Dto.RunId, item.Dto.DeviceId);
    var size = EstimateSize(item.Dto);

    while (true)
    {
      if (_items.TryGetValue(key, out var pending))
      {
        if (_items.TryUpdate(key, item, pending))
        {
          Interlocked.Add(ref _bytes, size - EstimateSize(pending.Dto));
          break;
        }

        continue;
      }

      // Reserve before inserting, so two producers for different keys cannot both see room and both add
      // past the budget. A producer that loses the insert gives its reservation back and loops to replace.
      if (Interlocked.Increment(ref _size) > maxItems ||
          Interlocked.Add(ref _bytes, size) > maxBytes)
      {
        Interlocked.Decrement(ref _size);
        Interlocked.Add(ref _bytes, -size);
        Interlocked.Increment(ref _droppedCount);
        return false;
      }

      if (_items.TryAdd(key, item))
      {
        break;
      }

      Interlocked.Decrement(ref _size);
      Interlocked.Add(ref _bytes, -size);
    }

    _enqueueSignal.Set();
    return true;
  }

  public async Task WaitForEnqueue(CancellationToken cancellationToken)
  {
    await _enqueueSignal.Wait(cancellationToken);
  }

  private static long EstimateSize(ScriptResultRequestDto dto)
  {
    return dto.Stdout.Length + dto.Stderr.Length + 256;
  }
}