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

    // Merge into the cached instances so the reference the page's selection tracks survives a
    // refresh. An unsaved edit is kept intact; a clean script drops its cached body so the next
    // open refetches, rather than showing a stale copy that could overwrite a newer save.
    var items = getResult.Value.Items.Select(i =>
    {
      if (TryGet(i.Id, out var existing))
      {
        // The folder is not part of the editor buffer, so take the server's value even while edits
        // are pending. Otherwise a save would carry a stale folder and move the script back.
        existing.FolderId = i.FolderId;

        if (!existing.HasUnsavedChanges)
        {
          existing.Name = i.Name;
          existing.Description = i.Description;
          existing.Content = null;
        }

        return existing;
      }

      return new ScriptViewModel(i);
    }).ToList();

    SetItems(items);
  }
}
