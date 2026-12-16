using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

namespace ControlR.Web.Client.Components.Dialogs;

public partial class CreateInstallerKeyDialog
{
  private CreateInstallerKeyResponseDto? _createdKey;

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Parameter]
  public Guid? TenantId { get; set; }

  private void Cancel()
  {
    MudDialog.Close(DialogResult.Cancel());
  }

  private void Close()
  {
    MudDialog.Close(DialogResult.Ok(true));
  }

  private void OnKeyCreated(CreateInstallerKeyResponseDto createdKey)
  {
    _createdKey = createdKey;
  }
}
