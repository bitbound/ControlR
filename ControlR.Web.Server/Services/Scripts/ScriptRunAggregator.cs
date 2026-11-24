namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Derives a run's aggregate counts and terminal status from its device rows. Shared by the result sink
/// and the deadline sweep so the two writers agree on when a run finishes and what its counts are.
/// </summary>
public static class ScriptRunAggregator
{
  public static async Task RecomputeRuns(
    AppDb db,
    IReadOnlyCollection<Guid> runIds,
    DateTimeOffset now,
    CancellationToken cancellationToken)
  {
    if (runIds.Count == 0)
    {
      return;
    }

    // Only in-progress runs are derived. A run the sweep already canceled, or one that reached a terminal
    // status, must not be re-opened by a late result or a second writer.
    var runs = await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => runIds.Contains(x.Id) && x.Status == ScriptRunStatus.InProgress)
      .Select(x => new { x.Id, x.TotalTargets })
      .ToListAsync(cancellationToken);

    var counts = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Where(x => runIds.Contains(x.RunId))
      .GroupBy(x => x.RunId)
      .Select(g => new
      {
        RunId = g.Key,
        Completed = g.Count(x => x.Status == ScriptRunResultStatus.Succeeded),
        Failed = g.Count(x =>
          x.Status == ScriptRunResultStatus.Failed ||
          x.Status == ScriptRunResultStatus.TimedOut ||
          x.Status == ScriptRunResultStatus.Unexpected),
        Skipped = g.Count(x =>
          x.Status == ScriptRunResultStatus.DeviceOffline ||
          x.Status == ScriptRunResultStatus.DeviceNotFound ||
          x.Status == ScriptRunResultStatus.Unauthorized ||
          x.Status == ScriptRunResultStatus.NoResponse ||
          x.Status == ScriptRunResultStatus.Canceled),
        Terminal = g.Count(x =>
          x.Status != ScriptRunResultStatus.Dispatched &&
          x.Status != ScriptRunResultStatus.Running),
      })
      .ToListAsync(cancellationToken);

    var countLookup = counts.ToDictionary(x => x.RunId);

    foreach (var run in runs)
    {
      if (!countLookup.TryGetValue(run.Id, out var c))
      {
        continue;
      }

      var allTerminal = c.Terminal >= run.TotalTargets;
      var status = !allTerminal ? ScriptRunStatus.InProgress :
        c.Completed == 0 ? ScriptRunStatus.Failed :
        c.Failed > 0 || c.Skipped > 0 ? ScriptRunStatus.PartiallyCompleted :
        ScriptRunStatus.Completed;

      await db.ScriptRuns
        .IgnoreQueryFilters()
        .Where(x => x.Id == run.Id)
        .ExecuteUpdateAsync(
          setters => setters
            .SetProperty(x => x.CompletedCount, c.Completed)
            .SetProperty(x => x.FailedCount, c.Failed)
            .SetProperty(x => x.SkippedCount, c.Skipped)
            .SetProperty(x => x.Status, status)
            .SetProperty(x => x.FinishedAt, allTerminal ? now : (DateTimeOffset?)null),
          cancellationToken);
    }
  }
}