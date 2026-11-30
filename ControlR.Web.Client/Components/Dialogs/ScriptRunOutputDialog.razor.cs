namespace ControlR.Web.Client.Components.Dialogs;

public partial class ScriptRunOutputDialog
{
  [EditorRequired]
  [Parameter]
  public string? Body { get; set; }

  [Inject]
  public required IClipboardManager ClipboardManager { get; set; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; set; }

  [Inject]
  public required ISnackbar Snackbar { get; set; }

  [EditorRequired]
  [Parameter]
  public string? Title { get; set; }

  private void Close()
  {
    MudDialog.Close();
  }

  private async Task CopyToClipboard()
  {
    if (string.IsNullOrEmpty(Body))
    {
      return;
    }

    try
    {
      await ClipboardManager.SetText(Body);
      Snackbar.Add("Output copied to clipboard.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Failed to copy to clipboard: {ex.Message}", Severity.Error);
    }
  }
}
