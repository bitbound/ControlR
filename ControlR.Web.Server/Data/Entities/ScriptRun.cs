using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// One firing of a schedule. Counters are written as results land so a run in flight can be read
/// without waiting for the last device, and a run left in progress after a crash is distinguishable
/// from one that finished.
/// </summary>
public class ScriptRun : TenantEntityBase
{
  /// <summary>
  /// How many of a schedule's most recent runs the runs endpoint returns. The runs panel shows recent
  /// history rather than a paged archive, and a schedule kept on a short interval otherwise accumulates
  /// rows faster than anyone can read them.
  /// </summary>
  public const int MaxReturnedRuns = 200;

  public int CompletedCount { get; set; }
  public int FailedCount { get; set; }
  public DateTimeOffset? FinishedAt { get; set; }
  public int SkippedCount { get; set; }

  /// <summary>
  /// The claim token that was held when this run was created. The sweep compares it against the
  /// schedule's current claim to tell a run whose holder is still working from one stranded by a
  /// holder that died, and it traces each run back to the claim attempt that produced it.
  /// </summary>
  public long ScheduleClaimToken { get; set; }

  public Guid ScheduleId { get; set; }
  public ScriptSchedule? Schedule { get; set; }

  public List<ScriptRunResult> Results { get; set; } = [];
  public DateTimeOffset StartedAt { get; set; }
  public ScriptRunStatus Status { get; set; }
  public int TotalTargets { get; set; }
}
