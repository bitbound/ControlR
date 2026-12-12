using ControlR.Libraries.Hosting;

namespace ControlR.Web.Server.Services.AgentInstaller;

public class AgentInstallerKeyUsageCleanupBackgroundService(
  IDbContextFactory<AppDb> dbContextFactory,
  IOptions<AppOptions> appOptions,
  TimeProvider timeProvider,
  ILogger<PeriodicBackgroundService> logger)
  : PeriodicBackgroundService(TimeSpan.FromHours(8), true, timeProvider, logger)
{
  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger _logger = logger;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task<int> CleanExpiredUsages(CancellationToken cancellationToken = default)
  {
    var cutoff = GetUsageHistoryCutoff();
    if (!cutoff.HasValue)
    {
      return 0;
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

    // A use-limited key's usage rows are its permanent consumption record; purging them would hand the
    // key its allowance back. Only time-based history is purgeable.
    var query = db.AgentInstallerKeyUsages
      .Where(x => x.CreatedAt < cutoff.Value)
      .Where(x => !db.AgentInstallerKeys.Any(k => k.Id == x.AgentInstallerKeyId && k.AllowedUses != null));

    var removedCount = await query.ExecuteDeleteCompat(db, cancellationToken);

    if (removedCount > 0)
    {
      _logger.LogInformation(
        "Removed {RemovedCount} expired installer key usage records older than {Cutoff}.",
        removedCount,
        cutoff.Value);
    }

    return removedCount;
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await CleanExpiredUsages(stoppingToken);
  }

  protected override async Task OnStartingAsync(CancellationToken stoppingToken)
  {
    await CleanExpiredUsages(stoppingToken);
  }

  private DateTimeOffset? GetUsageHistoryCutoff()
  {
    var historyDays = _appOptions.Value.AgentInstallerKeyHistoryDays;
    if (historyDays <= 0)
    {
      return null;
    }

    return _timeProvider.GetUtcNow() - TimeSpan.FromDays(historyDays);
  }
}
