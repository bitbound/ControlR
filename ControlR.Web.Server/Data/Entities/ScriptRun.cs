using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// One firing of a schedule. Its outcome is read from the device rows rather than stored here, so there
/// is no second copy for a writer to keep in step with them.
/// </summary>
public class ScriptRun : TenantEntityBase
{
  public List<ScriptRunResult> Results { get; set; } = [];
  public ScriptSchedule? Schedule { get; set; }
  public Guid ScheduleId { get; set; }
  public DateTimeOffset StartedAt { get; set; }
}
