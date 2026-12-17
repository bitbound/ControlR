using Microsoft.AspNetCore.Components.Web;

namespace ControlR.Web.Client.Components.Dialogs;

public partial class CreateScriptDialog : ComponentBase
{
  private string? _name;
  private int? _timeoutSeconds;

  [Parameter]
  public string? InitialName { get; set; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public required Func<string?, string?> NameValidator { get; set; }

  // The server has no default timeout, so Create stays off until the author picks one it accepts.
  private bool CanSubmit =>
    NameValidator(_name) is null &&
    _timeoutSeconds is { } seconds &&
    seconds >= DtoLimits.ScriptTimeoutSecondsMin &&
    seconds <= DtoLimits.ScriptTimeoutSecondsMax;

  protected override void OnInitialized()
  {
    _name = InitialName;
  }

  private void Cancel() => MudDialog.Cancel();

  private void InputKeyUp(KeyboardEventArgs args)
  {
    if (args.Key == "Enter")
    {
      Submit();
    }
  }

  private void OnNameChanged(string? value)
  {
    _name = value;
  }

  private void Submit()
  {
    if (!CanSubmit || _timeoutSeconds is not { } seconds || _name is not { } name)
    {
      return;
    }

    MudDialog.Close(DialogResult.Ok(new CreateScriptDialogResult(name.Trim(), seconds)));
  }
}
