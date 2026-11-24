using System.Threading.Channels;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Drains the script result queue and writes the rows in batches. The intake endpoint only enqueues, so
/// a fleet finishing together costs one batched write rather than a round trip and a disk flush per
/// device. A batch that fails to write is dropped. The agent's spool covers upload retries, and losing
/// an in-flight batch on a crash is an accepted trade for keeping this path simple.
/// </summary>
public class ScriptResultSink(
  Channel<ScriptResultBatchItem> resultQueue,
  IDbContextFactory<AppDb> dbContextFactory,
  ILogger<ScriptResultSink> logger) : BackgroundService
{
  public const int QueueCapacity = 1024;

  private const int MaxBatchSize = 256;

  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger<ScriptResultSink> _logger = logger;
  private readonly Channel<ScriptResultBatchItem> _resultQueue = resultQueue;

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    var reader = _resultQueue.Reader;

    while (!stoppingToken.IsCancellationRequested)
    {
      bool available;
      try
      {
        available = await reader.WaitToReadAsync(stoppingToken);
      }
      catch (OperationCanceledException)
      {
        break;
      }

      if (!available)
      {
        break;
      }

      var batch = new List<ScriptResultBatchItem>();
      while (batch.Count < MaxBatchSize && reader.TryRead(out var item))
      {
        batch.Add(item);
      }

      try
      {
        await WriteBatch(batch, stoppingToken);
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        break;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Failed to persist {Count} script results; dropping the batch.", batch.Count);
      }
    }
  }

  private async Task WriteBatch(List<ScriptResultBatchItem> batch, CancellationToken cancellationToken)
  {
    var runIds = batch.Select(x => x.Dto.RunId).Distinct().ToList();
    var deviceIds = batch.Select(x => x.Dto.DeviceId).Distinct().ToList();
    var now = DateTimeOffset.UtcNow;

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => runIds.Contains(x.RunId) && x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value))
      .ToListAsync(cancellationToken);

    var lookup = rows.ToDictionary(x => (x.RunId, DeviceId: x.DeviceId.GetValueOrDefault()));

    foreach (var item in batch)
    {
      if (!lookup.TryGetValue((item.Dto.RunId, item.Dto.DeviceId), out var row))
      {
        continue;
      }

      if (row.TenantId != item.TenantId || row.ExecutionId != item.Dto.ExecutionId)
      {
        continue;
      }

      row.ExitCode = item.Dto.ExitCode;
      row.Stdout = item.Dto.Stdout;
      row.StdoutTruncated = item.Dto.StdoutTruncated;
      row.Stderr = item.Dto.Stderr;
      row.StderrTruncated = item.Dto.StderrTruncated;
      row.TimedOut = item.Dto.TimedOut;
      row.Reason = null;
      row.FinishedAt = now;
      row.Status = item.Dto.TimedOut ? ScriptRunResultStatus.TimedOut :
        item.Dto.ExitCode == 0 ? ScriptRunResultStatus.Succeeded :
        ScriptRunResultStatus.Failed;
    }

    await db.SaveChangesAsync(cancellationToken);
  }
}
