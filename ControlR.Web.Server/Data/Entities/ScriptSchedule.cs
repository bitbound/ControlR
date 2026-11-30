using ControlR.Libraries.Api.Contracts.FilterSort;
using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// A tenant's standing instruction to run one stored script across a set of devices on a calendar
/// interval. The next window is stored so a missed one stays visible, and advancing it is what keeps
/// two server instances from dispatching the same window.
/// </summary>
public class ScriptSchedule : TenantEntityBase
{
  /// <summary>
  /// Opt-in to replaying the latest missed window on a device that comes back online, and only where that
  /// device's last attempt never executed. Off by default because a script with side effects is not always
  /// safe to run twice.
  /// </summary>
  public bool CatchUpMissedRuns { get; set; }

  /// <summary>
  /// Whose device permissions are re-checked before every run, so revoking access stops the schedule
  /// instead of leaving it running on a grant that no longer exists. Not a stored credential.
  /// </summary>
  public Guid CreatedById { get; set; }

  public bool IsEnabled { get; set; } = true;
  public DateTimeOffset? LastRunAt { get; set; }

  [StringLength(DtoLimits.ScriptScheduleNameMaxLength)]
  public required string Name { get; set; }
  public DateTimeOffset? NextRunAt { get; set; }
  public ScriptRepeatInterval RepeatInterval { get; set; } = ScriptRepeatInterval.Hourly;

  /// <summary>
  /// Set by a run-now request and cleared by the instance that dispatches it. A schedule that is turned
  /// off still honours it, because starting one by hand is deliberate and not a return to the interval
  /// it was left on.
  /// </summary>
  public bool RunOnDemand { get; set; }
  public List<ScriptRun> Runs { get; set; } = [];
  public ScriptDefinition? Script { get; set; }
  public Guid ScriptId { get; set; }

  /// <summary>
  /// Wall clock in <see cref="TimeZoneId"/>, stored without an offset so the hour survives a DST change.
  /// Every window is this plus a whole number of <see cref="RepeatInterval"/> units.
  /// </summary>
  public required DateTime StartAt { get; set; }

  /// <summary>
  /// Whether a device must match every tag, group, and customer target. Picked devices are always added,
  /// and narrowing is the default.
  /// </summary>
  public FilterMatchMode TargetFilterMatchMode { get; set; } = FilterMatchMode.All;
  public List<ScriptScheduleTarget> Targets { get; set; } = [];

  [StringLength(DtoLimits.ScriptScheduleTimeZoneIdMaxLength)]
  public required string TimeZoneId { get; set; }
  public DateTimeOffset? UpdatedAt { get; set; }

  /// <summary>
  /// The weekdays a weekly schedule runs on, all at the anchor's time. Null keeps the anchor's own
  /// weekday, which is what a schedule saved before this field existed carries.
  /// </summary>
  public ScriptWeekDays? WeekDays { get; set; }
}
