namespace ControlR.Web.Client.Components.Dialogs;

/// <summary>
/// A folder as the move picker shows it. <see cref="Id"/> is null for the tree root, and
/// <see cref="Path"/> is the root-to-folder chain joined with " / ".
/// </summary>
public sealed record ScriptFolderOption(Guid? Id, string Path);

public sealed record MoveScriptDialogResult(Guid? FolderId);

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
    _selected = Options.FirstOrDefault(o => o.Id == CurrentFolderId) ?? Options.FirstOrDefault();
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
