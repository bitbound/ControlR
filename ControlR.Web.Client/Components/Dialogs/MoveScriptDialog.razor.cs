namespace ControlR.Web.Client.Components.Dialogs;

public partial class MoveScriptDialog : ComponentBase
{
  private ScriptFolderOption? _selected;

  [Parameter]
  public required Guid? CurrentFolderId { get; set; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public required IReadOnlyList<ScriptFolderOption> Options { get; set; }

  [Parameter]
  public required string ScriptName { get; set; }

  protected override void OnInitialized()
  {
    // A stale folder id matches no option. Leave the selection empty so Move stays disabled until
    // the user picks a destination, rather than silently defaulting to the library root.
    _selected = Options.FirstOrDefault(o => o.Id == CurrentFolderId);
  }

  private void Cancel() => MudDialog.Cancel();

  private void Submit()
  {
    if (_selected is { } option)
    {
      MudDialog.Close(DialogResult.Ok(new MoveScriptDialogResult(option.Id)));
    }
  }
}
