using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// What a schedule fans out to. A group or tag is expanded when the schedule fires rather than when
/// it is saved, so a device enrolled after the schedule was created starts receiving it. Only the
/// column matching <see cref="Kind"/> is set.
/// </summary>
public class ScriptScheduleTarget : TenantEntityBase
{
  public Customer? Customer { get; set; }
  public Guid? CustomerId { get; set; }
  public Device? Device { get; set; }
  public DeviceGroup? DeviceGroup { get; set; }
  public Guid? DeviceGroupId { get; set; }
  public Guid? DeviceId { get; set; }
  public ScriptScheduleTargetKind Kind { get; set; }
  public ScriptSchedule? Schedule { get; set; }
  public Guid ScheduleId { get; set; }
  public Tag? Tag { get; set; }
  public Guid? TagId { get; set; }
}
