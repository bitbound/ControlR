using Microsoft.AspNetCore.Components.Authorization;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;
namespace ControlR.Web.Client.Components.Pages;

public partial class InstallerKeys
{
  private bool _canManageOthers;
  private Guid? _currentUserId;
  private bool _hasSelfWrite;
  private IEnumerable<InstallerKeyDto> _keys = [];
  private bool _loading = true;
  private string _searchString = "";
  private Guid _tenantId;

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Inject]
  public required IDialogService DialogService { get; init; }

  [Inject]
  public required ILogger<InstallerKeys> Logger { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  private Func<InstallerKeyDto, bool> QuickFilter => key =>
  {
    if (string.IsNullOrWhiteSpace(_searchString))
    {
      return true;
    }

    var dtoJson = JsonSerializer.Serialize(key);
    if (dtoJson.Contains(_searchString, StringComparison.OrdinalIgnoreCase))
    {
      return true;
    }

    return false;
  };

  protected override async Task OnInitializedAsync()
  {
    try
    {
      await base.OnInitializedAsync();

      var authState = await AuthState.GetAuthenticationStateAsync();
      if (authState.User.TryGetUserId(out var currentUserId))
      {
        _currentUserId = currentUserId;
      }
      _hasSelfWrite = authState.User.HasClientPolicy(PolicyNames.RequireInstallerKeySelfWrite);
      _canManageOthers = authState.User.HasClientPolicy(PolicyNames.RequireInstallerKeyOthersWrite);

      if (await AuthState.GetTenantId(Snackbar) is not { } tenantId)
      {
        _loading = false;
        return;
      }

      _tenantId = tenantId;
      await LoadKeys();
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Unexpected error during OnInitializedAsync for InstallerKeys.");
      Snackbar.Add("An error occurred initializing the installer keys page.", Severity.Error);
      _loading = false;
      await InvokeAsync(StateHasChanged);
    }
  }

  private bool CanManageKey(InstallerKeyDto key)
  {
    if (_canManageOthers)
    {
      return true;
    }

    return _hasSelfWrite && _currentUserId == key.CreatorId;
  }

  private async Task CreateKeyClicked()
  {
    try
    {
      var parameters = new DialogParameters
      {
        { nameof(CreateInstallerKeyDialog.TenantId), _tenantId }
      };

      var options = new DialogOptions
      {
        BackdropClick = false,
        FullWidth = true,
        MaxWidth = MaxWidth.Medium
      };

      var dialog = await DialogService.ShowAsync<CreateInstallerKeyDialog>("Create Installer Key", parameters, options);

      var result = await dialog.Result;
      if (result is null || result.Canceled || result.Data is not true)
      {
        return;
      }

      Snackbar.Add("Key created.", Severity.Success);
      await LoadKeys();
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error creating installer key.");
      Snackbar.Add("An error occurred while creating the key.", Severity.Error);
    }
  }

  private async Task DeleteKey(InstallerKeyDto key)
  {
    // A dimmed-but-hoverable row keeps the tooltip reachable, so the block is enforced here too.
    if (!key.CanDelete)
    {
      Snackbar.Add(DeleteTooltip(key), Severity.Info);
      return;
    }

    try
    {
      var parameters = new DialogParameters
      {
        { nameof(InstallerKeyDeleteDialog.KeyLabel), key.FriendlyName ?? key.Id.ToString() }
      };

      var dialog = await DialogService.ShowAsync<InstallerKeyDeleteDialog>("Confirm Delete", parameters);

      var result = await dialog.Result;
      if (result is null || result.Canceled || result.Data is not true)
      {
        return;
      }

      var apiResult = await ControlrApi.V1.InstallerKeys.DeleteInstallerKey(key.Id, _tenantId);
      if (apiResult.IsSuccess)
      {
        Snackbar.Add("Key deleted.", Severity.Success);
        await LoadKeys();
      }
      else
      {
        Snackbar.Add($"Failed to delete key: {apiResult.Reason}", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error deleting installer key {KeyId}.", key?.Id);
      Snackbar.Add("An error occurred while deleting the key.", Severity.Error);
    }
  }

  private string DeleteTooltip(InstallerKeyDto key) =>
    key.DeleteBlockedReason ?? "Delete this key";

  private async Task<bool> LoadKeys()
  {
    try
    {
      _loading = true;
      await InvokeAsync(StateHasChanged);

      var result = await ControlrApi.V1.InstallerKeys.GetAllInstallerKeys(_tenantId);
      if (result.IsSuccess)
      {
        _keys = result.Value.Items;
        return true;
      }
      else
      {
        Snackbar.Add("Failed to load installer keys.", Severity.Error);
        return false;
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error loading installer keys.");
      return false;
    }
    finally
    {
      _loading = false;
      await InvokeAsync(StateHasChanged);
    }
  }

  private async Task RefreshKeysClicked()
  {
    try
    {
      var refreshed = await LoadKeys();
      if (refreshed)
      {
        Snackbar.Add("Installer keys refreshed", Severity.Success);
      }
      else
      {
        Snackbar.Add("Failed to refresh installer keys.", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error refreshing installer keys.");
      Snackbar.Add("Failed to refresh installer keys.", Severity.Error);
    }
  }

  private async Task RenameKey(InstallerKeyDto key)
  {
    try
    {
      var newName = await DialogService.ShowPrompt(
          title: "Rename Key",
          subtitle: $"Enter a new name for the key \"{key.FriendlyName ?? key.Id.ToString()}\".",
          inputLabel: "New Name",
          inputHintText: "Enter a new name here.");

      if (string.IsNullOrWhiteSpace(newName))
      {
        return;
      }

      var result = await ControlrApi.V1.InstallerKeys.RenameInstallerKey(
          key.Id, _tenantId, new RenameInstallerKeyRequestDto(newName));

      if (result.IsSuccess)
      {
        Snackbar.Add("Key renamed.", Severity.Success);
        await LoadKeys();
      }
      else
      {
        Snackbar.Add($"Failed to rename key: {result.Reason}", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error renaming installer key {KeyId}.", key?.Id);
      Snackbar.Add("An error occurred while renaming the key.", Severity.Error);
    }
  }

  private async Task RestoreKey(InstallerKeyDto key)
  {
    try
    {
      var result = await ControlrApi.V1.InstallerKeys.UnrevokeInstallerKey(key.Id, _tenantId);
      if (result.IsSuccess)
      {
        Snackbar.Add("Key restored.", Severity.Success);
        await LoadKeys();
      }
      else
      {
        Snackbar.Add($"Failed to restore key: {result.Reason}", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error restoring installer key {KeyId}.", key?.Id);
      Snackbar.Add("An error occurred while restoring the key.", Severity.Error);
    }
  }

  private async Task RevokeKey(InstallerKeyDto key)
  {
    try
    {
      var parameters = new DialogParameters
      {
        { nameof(InstallerKeyRevokeDialog.KeyLabel), key.FriendlyName ?? key.Id.ToString() },
        { nameof(InstallerKeyRevokeDialog.UninstallsAgents), key.RevokeAutoUninstalls },
        { nameof(InstallerKeyRevokeDialog.BlocksAuth), key.RevokeBlocksAuth }
      };

      var options = new DialogOptions
      {
        CloseButton = true,
        MaxWidth = MaxWidth.Small,
        FullWidth = true
      };

      var dialog = await DialogService.ShowAsync<InstallerKeyRevokeDialog>(
          "Revoke Installer Key",
          parameters,
          options);

      var result = await dialog.Result;
      if (result is null || result.Canceled || result.Data is not InstallerKeyRevokedReason reason)
      {
        return;
      }

      var apiResult = await ControlrApi.V1.InstallerKeys.RevokeInstallerKey(
          key.Id,
          _tenantId,
          new RevokeInstallerKeyRequestDto(reason));

      if (apiResult.IsSuccess)
      {
        Snackbar.Add("Key revoked.", Severity.Success);
        await LoadKeys();
      }
      else
      {
        Snackbar.Add($"Failed to revoke key: {apiResult.Reason}", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error revoking installer key {KeyId}.", key?.Id);
      Snackbar.Add("An error occurred while revoking the key.", Severity.Error);
    }
  }

  private async Task ShowUsages(InstallerKeyDto key)
  {
    try
    {
      var parameters = new DialogParameters
        {
            { "KeyId", key.Id },
            { "TenantId", _tenantId },
            { "UsageCount", key.UsageCount }
        };

      var options = new DialogOptions
      {
        CloseButton = true,
        MaxWidth = MaxWidth.Medium,
        FullWidth = true
      };

      await DialogService.ShowAsync<InstallerKeyUsagesDialog>("Key Usages", parameters, options);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error showing usages for installer key {KeyId}.", key?.Id);
      Snackbar.Add("An error occurred while showing key usages.", Severity.Error);
    }
  }

  private Color StatusColor(InstallerKeyDto key) =>
    key.Status switch
    {
      InstallerKeyStatus.Active => Color.Success,
      InstallerKeyStatus.Exhausted => Color.Warning,
      InstallerKeyStatus.AutoUninstalls => Color.Error,
      _ => Color.Default
    };

  private string StatusText(InstallerKeyDto key)
  {
    var statusText = key.Status == InstallerKeyStatus.AutoUninstalls ? "Auto-Uninstalls" : key.Status.ToString();
    var revoked = key.Status is InstallerKeyStatus.AutoUninstalls or InstallerKeyStatus.Revoked;

    return revoked && key.RevokedReason is { } reason
      ? $"{statusText} - {reason}"
      : statusText;
  }
}
