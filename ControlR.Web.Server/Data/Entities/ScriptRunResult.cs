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
  /// <summary>
  /// The server's authoritative deadline for this device. Once it passes with no result, the sweep marks
  /// the row timed out. Null for a row that never dispatched, such as an offline or unauthorized device.
  /// </summary>
  public DateTimeOffset? Deadline { get; set; }
  public Device? Device { get; set; }
  public Guid? DeviceId { get; set; }
  public string? DeviceName { get; set; }

  /// <summary>
  /// The id the dispatch carried, keying the agent's local job and its result upload. The intake matches
  /// an incoming result to its row by this id.
  /// </summary>
  public Guid? ExecutionId { get; set; }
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
