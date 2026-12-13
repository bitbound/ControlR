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

  [Inject]
  public required TimeProvider TimeProvider { get; init; }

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

  // Mirrors the server's restore guards, so the menu entry only appears when the call will succeed.
  private bool CanRestoreKey(InstallerKeyDto key) =>
    key.RevokedReason != InstallerKeyRevokedReason.Compromised &&
    !key.RevokeAutoUninstalls &&
    !(key.Expiration is { } expiration && expiration < TimeProvider.GetUtcNow()) &&
    !(key.AllowedUses is { } allowedUses && key.TotalUsageCount >= allowedUses);

  private async Task DeleteKey(InstallerKeyDto key)
  {
    // A dimmed-but-hoverable row keeps the tooltip reachable, so the block is enforced here too.
    if (key.DeviceCount > 0)
    {
      Snackbar.Add(DeleteTooltip(key), Severity.Info);
      return;
    }

    try
    {
      var confirmed = await DialogService.ShowMessageBoxAsync(
          "Confirm Delete",
          $"Are you sure you want to delete the key \"{key.FriendlyName ?? key.Id.ToString()}\"?",
          yesText: "Delete",
          cancelText: "Cancel");

      if (confirmed != true)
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
    key.DeviceCount > 0
      ? $"Installed on {key.DeviceCount} device{(key.DeviceCount == 1 ? string.Empty : "s")}. Revoke it instead."
      : "Delete this key";

  // This is a display reading of the key's facts. The server still decides whether an install succeeds.
  private KeyStatus GetStatus(InstallerKeyDto key)
  {
    if (key.RevokedAt is not null)
    {
      return key.RevokeAutoUninstalls || key.RevokedReason == InstallerKeyRevokedReason.Compromised
        ? KeyStatus.AutoUninstalls
        : KeyStatus.Revoked;
    }

    if (key.AllowedUses is { } allowedUses && key.TotalUsageCount >= allowedUses)
    {
      return KeyStatus.Exhausted;
    }

    return key.Expiration is { } expiration && expiration < TimeProvider.GetUtcNow()
      ? KeyStatus.Expired
      : KeyStatus.Active;
  }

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
      var result = await ControlrApi.V1.InstallerKeys.GetInstallerKeyUsages(key.Id, _tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add($"Failed to load key usages: {result.Reason}", Severity.Error);
        return;
      }

      var parameters = new DialogParameters
        {
            { "Usages", result.Value.Items }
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
    GetStatus(key) switch
    {
      KeyStatus.Active => Color.Success,
      KeyStatus.Exhausted => Color.Warning,
      KeyStatus.AutoUninstalls => Color.Error,
      KeyStatus.Revoked => Color.Secondary,
      _ => Color.Default
    };

  private string StatusText(InstallerKeyDto key)
  {
    var status = GetStatus(key);
    var statusText = status == KeyStatus.AutoUninstalls ? "Auto-Uninstalls" : status.ToString();
    var revoked = status is KeyStatus.AutoUninstalls or KeyStatus.Revoked;

    return revoked && key.RevokedReason is { } reason
      ? $"{statusText} - {reason}"
      : statusText;
  }

  private enum KeyStatus
  {
    Active,
    AutoUninstalls,
    Expired,
    Exhausted,
    Revoked
  }
}
