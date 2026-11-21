namespace ControlR.Web.Client.Components.Dialogs;

public partial class EditServiceAccountDialog : ComponentBase
{
  private string _description = string.Empty;
  private string _name = string.Empty;

  [Parameter]
  public string? Description { get; set; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public required string Name { get; set; }

  protected override void OnInitialized()
  {
    _name = Name;
    _description = Description ?? string.Empty;
  }

  private void Cancel() => MudDialog.Cancel();

  private void Save()
  {
    var name = _name.Trim();
    var description = string.IsNullOrWhiteSpace(_description) ? null : _description.Trim();

    var result = new EditServiceAccountDialogResult(name, description);
    MudDialog.Close(DialogResult.Ok(result));
  }
}
