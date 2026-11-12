using Microsoft.AspNetCore.Components.Authorization;

namespace ControlR.Web.Client.StateManagement.Stores;

public interface IScriptStore : IStoreBase<ScriptViewModel>
{ }

public class ScriptStore(
  IControlrApi controlrApi,
  ISnackbar snackbar,
  ILogger<ScriptStore> logger,
  AuthenticationStateProvider authState)
  : StoreBase<ScriptViewModel>(controlrApi, snackbar, logger), IScriptStore
{
  private readonly AuthenticationStateProvider _authState = authState;

  protected override Guid GetItemId(ScriptViewModel dto) => dto.Id;

  protected override IEnumerable<ScriptViewModel> OrderItems(IEnumerable<ScriptViewModel> items) =>
    items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase);

  protected override async Task RefreshImpl()
  {
    if (await _authState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var getResult = await ControlrApi.V1.Scripts.GetAllScripts(tenantId);
    if (!getResult.IsSuccess)
    {
      Snackbar.Add(getResult.Reason, Severity.Error);
      return;
    }

    SetItems(getResult.Value.Items.Select(i => new ScriptViewModel(i)));
  }
}
