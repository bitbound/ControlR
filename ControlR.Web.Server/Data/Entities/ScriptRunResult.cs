using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// What one device produced for one run. A device that was offline or that the schedule's identity no
/// longer reaches still gets a row, so the gap is reported rather than left as a missing result the
/// reader has to infer. The device name is copied here rather than read through the relationship, so
/// unenrolling a device does not silently shorten the history of a run that reached it.
/// </summary>
public class ScriptRunResult : TenantEntityBase
{
  public Device? Device { get; set; }
  public Guid? DeviceId { get; set; }
  public string? DeviceName { get; set; }
  public int? ExitCode { get; set; }
  public DateTimeOffset? FinishedAt { get; set; }
  public string? Reason { get; set; }
  public ScriptRun? Run { get; set; }
  public Guid RunId { get; set; }
  public DateTimeOffset StartedAt { get; set; }
  public ScriptRunResultStatus Status { get; set; }
  public string? Stderr { get; set; }
  public bool StderrTruncated { get; set; }
  public string? Stdout { get; set; }
  public bool StdoutTruncated { get; set; }
  public bool TimedOut { get; set; }
}
