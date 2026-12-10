using ControlR.Libraries.Hosting;
using ControlR.Web.Server.Data.Enums;

namespace ControlR.Web.Server.Services.Users;

public class ExternalUserCleanupBackgroundService(
  IDbContextFactory<AppDb> dbContextFactory,
  IOptions<AppOptions> appOptions,
  TimeProvider timeProvider,
  ILogger<PeriodicBackgroundService> logger)
  : PeriodicBackgroundService(TimeSpan.FromDays(1), true, timeProvider, logger)
{
  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private readonly ILogger _logger = logger;
  private readonly TimeProvider _timeProvider = timeProvider;

  public async Task<int> CleanExpiredExternalUsers(CancellationToken cancellationToken = default)
  {
    var cutoff = GetExternalUserCleanupCutoff();
    if (!cutoff.HasValue)
    {
      return 0;
    }

    await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
    var expired = await db.Users
      .Where(x => x.AccountType == AccountType.ExternalUser)
      .Where(x => x.LastLogin != null && x.LastLogin < cutoff.Value)
      .Select(x => new { x.Id, x.Email })
      .ToListAsync(cancellationToken);

    if (expired.Count == 0)
    {
      return 0;
    }

    var expiredUserIds = expired.Select(x => x.Id).ToList();

    // An invite row identifies a person by email, so it is that person's data and goes with the
    // account, in every tenant, matching how the account claim path looks one up.
    var inviteeEmails = expired
      .Select(x => (x.Email ?? string.Empty).Trim().ToLower())
      .Where(x => x.Length > 0)
      .Distinct()
      .ToList();

    if (db.Database.IsRelational())
    {
      if (inviteeEmails.Count > 0)
      {
        await db.TenantInvites
          .IgnoreQueryFilters()
          .Where(x => inviteeEmails.Contains(x.InviteeEmail))
          .ExecuteDeleteAsync(cancellationToken);
      }

      await db.Users
        .Where(x => expiredUserIds.Contains(x.Id))
        .ExecuteDeleteAsync(cancellationToken);
    }
    else
    {
      var expiredUsers = await db.Users
        .Where(x => expiredUserIds.Contains(x.Id))
        .ToListAsync(cancellationToken);
      db.Users.RemoveRange(expiredUsers);

      if (inviteeEmails.Count > 0)
      {
        var invites = await db.TenantInvites
          .IgnoreQueryFilters()
          .Where(x => inviteeEmails.Contains(x.InviteeEmail))
          .ToListAsync(cancellationToken);
        db.TenantInvites.RemoveRange(invites);
      }

      await db.SaveChangesAsync(cancellationToken);
    }

    _logger.LogWarning(
      "Removed {RemovedCount} expired external user accounts with last login before {Cutoff}. User IDs: {UserIds}",
      expiredUserIds.Count,
      cutoff.Value,
      expiredUserIds);

    return expiredUserIds.Count;
  }

  protected override async Task HandleElapsed(CancellationToken stoppingToken)
  {
    await CleanExpiredExternalUsers(stoppingToken);
  }

  protected override async Task OnStartingAsync(CancellationToken stoppingToken)
  {
    await CleanExpiredExternalUsers(stoppingToken);
  }

  private DateTimeOffset? GetExternalUserCleanupCutoff()
  {
    var cleanupDays = _appOptions.Value.ExternalUserCleanupAfterDays;

    // Zero or negative disables cleanup by config intent.
    if (cleanupDays < 1)
    {
      return null;
    }

    return _timeProvider.GetUtcNow() - TimeSpan.FromDays(cleanupDays);
  }
}
