using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// One firing of a schedule. Its outcome is read from the device rows rather than stored here, so there
/// is no second copy for a writer to keep in step with them.
/// </summary>
public class ScriptRun : TenantEntityBase
{
  /// <summary>
  /// How many of a schedule's most recent runs the runs endpoint returns. The runs panel shows recent
  /// history rather than a paged archive, and a schedule kept on a short interval otherwise accumulates
  /// rows faster than anyone can read them.
  /// </summary>
  public const int MaxReturnedRuns = 200;

  public List<ScriptRunResult> Results { get; set; } = [];
  public ScriptSchedule? Schedule { get; set; }
  public Guid ScheduleId { get; set; }
  public DateTimeOffset StartedAt { get; set; }
}
