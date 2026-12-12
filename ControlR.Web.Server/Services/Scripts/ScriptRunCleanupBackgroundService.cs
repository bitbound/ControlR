using ControlR.Libraries.Hosting;

namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Periodically deletes script runs that started before <see cref="AppOptions.ScriptRunRetentionDays"/>
/// days ago, in bounded batches. Their result rows go with them through the run-to-result cascade, so
/// results are never deleted on their own.
/// </summary>
public class ScriptRunCleanupBackgroundService(
  IDbContextFactory<AppDb> dbContextFactory,
  IOptions<AppOptions> appOptions,
  TimeProvider timeProvider,
  ILogger<PeriodicBackgroundService> logger)
  : PeriodicBackgroundService(TimeSpan.FromHours(24), true, timeProvider, logger)
{
  private const int CleanupBatchSize = 200;

  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger _logger = logger;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task<int> CleanExpiredRuns(CancellationToken cancellationToken = default)
  {
    var cutoff = GetRetentionCutoff();
    if (!cutoff.HasValue)
    {
      return 0;
    }

    var totalRemoved = 0;
    while (true)
    {
      cancellationToken.ThrowIfCancellationRequested();

      var removedCount = await RemoveBatch(cutoff.Value, cancellationToken);
      if (removedCount == 0)
      {
        break;
      }

      totalRemoved += removedCount;
    }

    if (totalRemoved > 0)
    {
      _logger.LogInformation(
        "Removed {RemovedCount} script run(s) started before {Cutoff}.",
        totalRemoved,
        cutoff.Value);
    }

    return totalRemoved;
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await CleanExpiredRuns(stoppingToken);
  }

  protected override async Task OnStartingAsync(CancellationToken stoppingToken)
  {
    await CleanExpiredRuns(stoppingToken);
  }

  private DateTimeOffset? GetRetentionCutoff()
  {
    var retentionDays = _appOptions.Value.ScriptRunRetentionDays;
    if (retentionDays <= 0)
    {
      return null;
    }

    return _timeProvider.GetUtcNow() - TimeSpan.FromDays(retentionDays);
  }

  private async Task<int> RemoveBatch(DateTimeOffset cutoff, CancellationToken cancellationToken)
  {
    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    // Retention is instance-wide, so the sweep carries no tenant predicate.
    var runIds = await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => x.StartedAt < cutoff)
      .OrderBy(x => x.Id)
      .Take(CleanupBatchSize)
      .Select(x => x.Id)
      .ToListAsync(cancellationToken);

    if (runIds.Count == 0)
    {
      return 0;
    }

    return await db.ScriptRuns
      .IgnoreQueryFilters()
      .Where(x => runIds.Contains(x.Id))
      .ExecuteDeleteCompat(db, cancellationToken);
  }
}
