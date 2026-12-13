namespace ControlR.Web.Client.Components.Dialogs;

public partial class InstallerKeyDeleteDialog : ComponentBase
{
  [Parameter]
  public string KeyLabel { get; set; } = "";

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  private void Cancel() => MudDialog.Cancel();

  private void Confirm() => MudDialog.Close(DialogResult.Ok(true));
}
