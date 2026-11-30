using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// What one device produced for one run. A device that was offline or that the schedule's identity no
/// longer reaches still gets a row, so the gap is reported rather than left as a missing result the
/// reader has to infer. The device name, alias, and customer name are copied here rather than read
/// through the relationship, so unenrolling a device does not blank them on a run that reached it.
/// </summary>
public class ScriptRunResult : TenantEntityBase
{
  [StringLength(100)]
  public string? Alias { get; set; }

  [StringLength(100)]
  public string? CustomerName { get; set; }

  /// <summary>
  /// When the server stops expecting a result. It is the dispatch cutoff plus room for the upload to
  /// arrive. Null for a row that never dispatched, such as an offline or unauthorized device.
  /// </summary>
  public DateTimeOffset? Deadline { get; set; }
  public Device? Device { get; set; }
  public Guid? DeviceId { get; set; }

  [StringLength(Device.MaxNameLength)]
  public string? DeviceName { get; set; }
  public int? ExitCode { get; set; }
  public DateTimeOffset? FinishedAt { get; set; }

  [StringLength(500)]
  public string? Reason { get; set; }
  public ScriptRun? Run { get; set; }
  public Guid RunId { get; set; }
  public DateTimeOffset StartedAt { get; set; }
  public ScriptRunResultStatus Status { get; set; }

  [StringLength(DtoLimits.ScriptResultOutputMaxLength)]
  public string? Stderr { get; set; }
  public bool StderrTruncated { get; set; }

  [StringLength(DtoLimits.ScriptResultOutputMaxLength)]
  public string? Stdout { get; set; }
  public bool StdoutTruncated { get; set; }
}
