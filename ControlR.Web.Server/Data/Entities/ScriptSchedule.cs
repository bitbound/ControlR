using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A tenant's standing instruction to run one stored script across a set of devices on an interval.
/// The next occurrence is stored rather than derived so a missed window is visible instead of silently
/// recomputed. Advancing it is also what keeps two server instances from dispatching the same window.
/// </summary>
public class ScriptSchedule : TenantEntityBase
{
  /// <summary>
  /// Opt-in to running the latest missed window when a targeted device comes back online. Off by default
  /// because re-running is not always safe for scripts with side effects; the schedule author accepts that.
  /// </summary>
  public bool CatchUpMissedRuns { get; set; }

  /// <summary>
  /// Whose device permissions are re-checked before every run. Not a stored credential, only an
  /// identity to evaluate against, so revoking access stops the schedule rather than leaving it
  /// running on a grant that no longer exists.
  /// </summary>
  public Guid CreatedById { get; set; }
  public int IntervalMinutes { get; set; } = DtoLimits.ScriptScheduleIntervalMinutesDefault;
  public bool IsEnabled { get; set; } = true;
  public DateTimeOffset? LastRunAt { get; set; }

  [StringLength(DtoLimits.ScriptScheduleNameMaxLength)]
  public required string Name { get; set; }
  public DateTimeOffset? NextRunAt { get; set; }

  /// <summary>
  /// Set by a run-now request and cleared by the instance that dispatches it. A schedule that is turned
  /// off still honours it, because starting one by hand is deliberate and not a return to the interval
  /// it was left on.
  /// </summary>
  public bool RunOnDemand { get; set; }
  public List<ScriptRun> Runs { get; set; } = [];
  public ScriptDefinition? Script { get; set; }
  public Guid ScriptId { get; set; }
  public List<ScriptScheduleTarget> Targets { get; set; } = [];
  public DateTimeOffset? UpdatedAt { get; set; }
}
