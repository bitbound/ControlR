using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A tenant's standing instruction to run one stored script across a set of devices on an interval.
/// The next occurrence is stored rather than derived so a missed window is visible instead of silently
/// recomputed, and the claim columns let several server instances compete for the same due schedule
/// without running it twice.
/// </summary>
public class ScriptSchedule : TenantEntityBase
{

  /// <summary>
  /// A year in minutes. The interval is an int, and without a ceiling a schedule can be pushed out
  /// past any window a reader would recognize as a schedule.
  /// </summary>
  public const int MaxIntervalMinutes = 525600;
  public const int MaxNameLength = 200;
  public const int MinIntervalMinutes = 1;

  /// <summary>
  /// How long a claim is held before another instance may take the schedule. Dispatch is fire-and-forget,
  /// so the holder only needs the lease while it pushes the batch, not while the devices run. The
  /// per-device deadline, not this lease, is what expires a long run.
  /// </summary>
  public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(10);

  /// <summary>
  /// Opt-in to running the latest missed window when a targeted device comes back online. Off by default
  /// because re-running is not always safe for scripts with side effects; the schedule author accepts that.
  /// </summary>
  public bool CatchUpMissedRuns { get; set; }

  /// <summary>
  /// The instance holding the claim, or null while free. A claim is only honoured while
  /// <see cref="ClaimExpiresAt"/> is still in the future.
  /// </summary>
  public string? ClaimedBy { get; set; }
  public DateTimeOffset? ClaimExpiresAt { get; set; }

  /// <summary>
  /// Incremented on every claim. A result write must carry the value it was dispatched with, which is
  /// what stops a node that paused and resumed from writing into a run another node already reclaimed.
  /// </summary>
  public long ClaimToken { get; set; }

  /// <summary>
  /// Whose device permissions are re-checked before every run. Not a stored credential, only an
  /// identity to evaluate against, so revoking access stops the schedule rather than leaving it
  /// running on a grant that no longer exists.
  /// </summary>
  public Guid CreatedById { get; set; }
  public int IntervalMinutes { get; set; } = 60;
  public bool IsEnabled { get; set; } = true;
  public DateTimeOffset? LastRunAt { get; set; }

  [StringLength(MaxNameLength)]
  public required string Name { get; set; }
  public DateTimeOffset? NextRunAt { get; set; }

  /// <summary>
  /// Set by a run-now request and cleared by the instance that claims it. A schedule that is turned off
  /// still honours it, because starting one by hand is deliberate and not a return to the interval it
  /// was left on.
  /// </summary>
  public bool RunOnDemand { get; set; }
  public List<ScriptRun> Runs { get; set; } = [];
  public ScriptDefinition? Script { get; set; }
  public Guid ScriptId { get; set; }
  public List<ScriptScheduleTarget> Targets { get; set; } = [];
  public DateTimeOffset? UpdatedAt { get; set; }
}
