using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;

namespace ControlR.Web.Client.Components.Dialogs;

public partial class CreateInviteDialog : ComponentBase
{
  private EditContext? _editContext;
  private InputModel _inputModel = new();

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  protected override void OnInitialized()
  {
    _editContext = new EditContext(_inputModel);
  }

  private void Cancel() => MudDialog.Cancel();

  private void HandleKeyDown(KeyboardEventArgs args)
  {
    if (args.Key == "Enter")
    {
      Submit();
    }
  }

  private void Submit()
  {
    if (_editContext?.Validate() != true)
    {
      return;
    }

    MudDialog.Close(DialogResult.Ok(_inputModel.Email.Trim()));
  }

  private sealed class InputModel
  {
    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;
  }
}
