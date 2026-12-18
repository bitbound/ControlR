namespace ControlR.Web.Client.Components.Dialogs;

public partial class DeleteScriptDialog : ComponentBase
{
  [Parameter]
  public required bool CanEditSchedules { get; set; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public required IReadOnlyList<string> ScheduleNames { get; set; }

  [Parameter]
  public required string ScriptName { get; set; }

  // Stopping a schedule on the script is a schedule edit, so it needs the schedule write permission.
  private bool CanConfirm => ScheduleNames.Count == 0 || CanEditSchedules;

  private void Cancel() => MudDialog.Cancel();

  private void Confirm() => MudDialog.Close(DialogResult.Ok(true));
}
