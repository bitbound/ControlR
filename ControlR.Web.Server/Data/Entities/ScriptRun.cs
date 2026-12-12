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

  /// <summary>
  /// The script this run fired for. A schedule repointed later cannot redirect a pending run to a
  /// different script. Null only after the definition was deleted, which history outlives; its
  /// waiting rows stop with it rather than being served.
  /// </summary>
  public ScriptDefinition? Script { get; set; }

  /// <summary>
  /// The script text this run executes, saved at creation so a later edit cannot change a pending run.
  /// Null only when the script was already gone, in which case no device row is waiting.
  /// </summary>
  public string? ScriptContent { get; set; }
  public Guid? ScriptId { get; set; }
  public DateTimeOffset StartedAt { get; set; }

  /// <summary>
  /// The timeout the script had when the run was created, saved for the same reason as the text.
  /// </summary>
  public int? TimeoutSeconds { get; set; }
}
