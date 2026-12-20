namespace ControlR.Web.Client.Components.Shared;

public partial class SecretDisplay
{
  private bool _isSecretShown;

  [Inject]
  public required IClipboardManager ClipboardManager { get; set; }

  [Parameter]
  public bool Revealable { get; set; }

  [Parameter]
  public required string Secret { get; set; }

  [Parameter]
  public string SecretLabel { get; set; } = "Secret Key";

  [Inject]
  public required ISnackbar Snackbar { get; set; }

  [Parameter]
  public string? Subtitle { get; set; }

  [Parameter]
  public string SubtitleLabel { get; set; } = "Name";

  private InputType FieldInputType =>
    !Revealable || _isSecretShown ? InputType.Text : InputType.Password;

  private async Task CopyToClipboard()
  {
    try
    {
      await ClipboardManager.SetText(Secret);
      Snackbar.Add("Copied to clipboard", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Failed to copy to clipboard: {ex.Message}", Severity.Error);
    }
  }

  private void ToggleSecretVisibility()
  {
    _isSecretShown = !_isSecretShown;
  }
}
