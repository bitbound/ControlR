namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
///   Drains <see cref="IScriptResultQueue"/> and persists script results in batches. The intake endpoint
///   never writes the database; this is the only writer of result output, so a fleet finishing together
///   costs one batched write rather than a round trip per device.
/// </summary>
/// <remarks>
///   The run's aggregate counts and terminal status are derived from its device rows here rather than
///   maintained as incremental deltas, because several nodes' sinks and the deadline sweep write the same
///   run concurrently. A late genuine result still overwrites a row the sweep already marked timed out.
/// </remarks>
public class ScriptResultSink(
  IScriptResultQueue resultQueue,
  IDbContextFactory<AppDb> dbContextFactory,
  TimeProvider timeProvider,
  ILogger<ScriptResultSink> logger) : BackgroundService
{
  private const int MaxItemsPerDrain = 1_000;

  private static readonly TimeSpan _drainCoalesceWindow = TimeSpan.FromSeconds(1);
  private static readonly TimeSpan _drainFailureBackoff = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan _shutdownPersistenceGrace = TimeSpan.FromSeconds(3);

  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    while (!stoppingToken.IsCancellationRequested)
    {
      try
      {
        await resultQueue.WaitForEnqueue(stoppingToken);
        await Task.Delay(_drainCoalesceWindow, timeProvider, stoppingToken);

        while (!stoppingToken.IsCancellationRequested &&
               await Drain(stoppingToken) == MaxItemsPerDrain)
        {
        }
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        break;
      }
      catch (Exception ex)
      {
        logger.LogError(ex, "Unexpected error in the script result sink. Backing off.");
        await Task.Delay(_drainFailureBackoff, timeProvider, stoppingToken).IgnoreOperationCanceledException();
      }
    }

    try
    {
      using var shutdownGrace = new CancellationTokenSource(_shutdownPersistenceGrace);
      while (await Drain(shutdownGrace.Token) == MaxItemsPerDrain)
      {
      }
    }
    catch (Exception ex)
    {
      logger.LogError(ex, "Failed to flush the script result queue during shutdown.");
    }
  }

  private async Task ApplyBatch(List<ScriptResultBatchItem> batch, CancellationToken cancellationToken)
  {
    var runIds = batch.Select(x => x.Dto.RunId).Distinct().ToList();
    var deviceIds = batch.Select(x => x.Dto.DeviceId).Distinct().ToList();
    var now = timeProvider.GetUtcNow();

    await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

    var rows = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => runIds.Contains(x.RunId) && x.DeviceId != null && deviceIds.Contains(x.DeviceId.Value))
      .ToListAsync(cancellationToken);

    var lookup = rows.ToDictionary(x => (x.RunId, DeviceId: x.DeviceId.GetValueOrDefault()));
    var touchedRunIds = new HashSet<Guid>();

    foreach (var item in batch)
    {
      if (!lookup.TryGetValue((item.Dto.RunId, item.Dto.DeviceId), out var row))
      {
        logger.LogWarning(
          "Dropping script result for device {DeviceId} run {RunId}. No dispatched row matches it.",
          item.Dto.DeviceId, item.Dto.RunId);
        continue;
      }

      if (row.TenantId != item.TenantId || row.ExecutionId != item.Dto.ExecutionId)
      {
        logger.LogWarning(
          "Dropping script result for device {DeviceId} run {RunId}. Its tenant or execution id does not " +
          "match the dispatch.",
          item.Dto.DeviceId, item.Dto.RunId);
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

      touchedRunIds.Add(row.RunId);
    }

    if (touchedRunIds.Count == 0)
    {
      return;
    }

    await db.SaveChangesAsync(cancellationToken);
    await ScriptRunAggregator.RecomputeRuns(db, touchedRunIds, now, cancellationToken);
  }

  private async Task<int> Drain(CancellationToken cancellationToken)
  {
    var batch = resultQueue.DequeueBatch(MaxItemsPerDrain);
    if (batch.Count == 0)
    {
      return 0;
    }

    // Lock rows in a stable order so two drains cannot deadlock against each other.
    batch.Sort(static (x, y) =>
    {
      var run = x.Dto.RunId.CompareTo(y.Dto.RunId);
      return run != 0 ? run : x.Dto.DeviceId.CompareTo(y.Dto.DeviceId);
    });

    try
    {
      await ApplyBatch(batch, cancellationToken);
    }
    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
    {
      logger.LogError(ex, "Failed to persist a batch of {BatchCount} script results. Retrying once.", batch.Count);
      await Task.Delay(_drainFailureBackoff, timeProvider, cancellationToken);
      await ApplyBatch(batch, cancellationToken);
    }

    return batch.Count;
  }
}