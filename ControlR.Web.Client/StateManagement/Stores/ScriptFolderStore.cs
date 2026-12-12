using Microsoft.AspNetCore.Components.Authorization;
using ScriptFolderDto = ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts.ScriptFolderResponseDto;

namespace ControlR.Web.Client.StateManagement.Stores;

public interface IScriptFolderStore : IStoreBase<ScriptFolderDto>
{ }

/// <summary>
/// Holds the whole tree flat. The page builds the hierarchy from ParentId, which keeps a move to a
/// single call and avoids a round trip per level.
/// </summary>
public class ScriptFolderStore(
  IControlrApi controlrApi,
  ISnackbar snackbar,
  ILogger<ScriptFolderStore> logger,
  AuthenticationStateProvider authState)
  : StoreBase<ScriptFolderDto>(controlrApi, snackbar, logger), IScriptFolderStore
{
  private readonly AuthenticationStateProvider _authState = authState;

  protected override Guid GetItemId(ScriptFolderDto dto) => dto.Id;

  protected override IEnumerable<ScriptFolderDto> OrderItems(IEnumerable<ScriptFolderDto> items) =>
    items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase);

  protected override async Task RefreshImpl()
  {
    if (await _authState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var getResult = await ControlrApi.V1.ScriptFolders.GetAllFolders(tenantId);
    if (!getResult.IsSuccess)
    {
      Snackbar.Add(getResult.Reason, Severity.Error);
      return;
    }

    SetItems(getResult.Value.Items);
  }
}
