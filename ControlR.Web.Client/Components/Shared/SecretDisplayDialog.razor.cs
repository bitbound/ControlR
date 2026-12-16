namespace ControlR.Web.Client.Components.Shared;

public partial class SecretDisplayDialog
{
  public static DialogOptions DefaultOptions => new()
  {
    BackdropClick = false,
    FullWidth = true,
    MaxWidth = MaxWidth.Small
  };

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public required string Secret { get; set; }

  [Parameter]
  public string SecretLabel { get; set; } = "Secret Key";

  [Parameter]
  public string? Subtitle { get; set; }

  [Parameter]
  public string SubtitleLabel { get; set; } = "Name";

  [Parameter]
  public required string Title { get; set; }

  private void Close()
  {
    MudDialog.Close(DialogResult.Ok(true));
  }
}
