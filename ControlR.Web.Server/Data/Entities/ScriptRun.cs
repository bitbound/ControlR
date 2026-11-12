using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// One firing of a schedule. Counters are written as results land so a run in flight can be read
/// without waiting for the last device, and a run left in progress after a crash is distinguishable
/// from one that finished.
/// </summary>
public class ScriptRun : TenantEntityBase
{
  public int CompletedCount { get; set; }
  public int FailedCount { get; set; }
  public DateTimeOffset? FinishedAt { get; set; }
  public int SkippedCount { get; set; }

  /// <summary>
  /// The schedule's claim token when this run was dispatched. A result write that arrives carrying a
  /// different token belongs to a run another instance already owns and is discarded.
  /// </summary>
  public long ScheduleClaimToken { get; set; }

  public Guid ScheduleId { get; set; }
  public ScriptSchedule? Schedule { get; set; }

  public List<ScriptRunResult> Results { get; set; } = [];
  public DateTimeOffset StartedAt { get; set; }
  public ScriptRunStatus Status { get; set; }
  public int TotalTargets { get; set; }
}
