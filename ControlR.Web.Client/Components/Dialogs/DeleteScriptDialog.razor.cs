namespace ControlR.Web.Client.Components.Dialogs;

public partial class DeleteScriptDialog : ComponentBase
{
  [Parameter]
  public required bool CanDeleteSchedules { get; set; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public required IReadOnlyList<string> ScheduleNames { get; set; }

  [Parameter]
  public required string ScriptName { get; set; }

  // A schedule on the script takes the delete out of the caller's hands without the schedule permission.
  private bool CanConfirm => ScheduleNames.Count == 0 || CanDeleteSchedules;

  private void Cancel() => MudDialog.Cancel();

  private void Confirm() => MudDialog.Close(DialogResult.Ok(true));
}
