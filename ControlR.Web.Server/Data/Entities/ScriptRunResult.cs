using ControlR.Web.Server.Data.Entities.Bases;
using System.ComponentModel.DataAnnotations;

namespace ControlR.Web.Server.Data.Entities;

/// <summary>
/// One device's row for one run. Every targeted device gets a row, waiting or denied, so the outcome is
/// recorded rather than left as a missing result. The device name, alias, and customer name are copied
/// here so unenrolling a device does not blank them on a run that reached it.
/// </summary>
public class ScriptRunResult : TenantEntityBase
{
  [StringLength(100)]
  public string? Alias { get; set; }

  [StringLength(100)]
  public string? CustomerName { get; set; }

  /// <summary>
  /// The dispatch cutoff plus room for the upload to arrive; the pull offers the row only before it. Null
  /// only for a row closed at creation (denied, or the script is gone).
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

  /// <summary>
  /// The command the device reported running, written by the result upload so the audit records what
  /// executed rather than what was merely offered. Null until a report arrives.
  /// </summary>
  [StringLength(DtoLimits.ScriptContentMaxLength)]
  public string? ScriptContent { get; set; }
  public DateTimeOffset StartedAt { get; set; }
  public ScriptRunResultStatus Status { get; set; }

  [StringLength(DtoLimits.ScriptResultOutputMaxLength)]
  public string? Stderr { get; set; }
  public bool StderrTruncated { get; set; }

  [StringLength(DtoLimits.ScriptResultOutputMaxLength)]
  public string? Stdout { get; set; }
  public bool StdoutTruncated { get; set; }

  public int? TimeoutSeconds { get; set; }
}
