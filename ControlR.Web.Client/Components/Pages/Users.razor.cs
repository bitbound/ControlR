using Microsoft.AspNetCore.Components.Authorization;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Users;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Invites;

namespace ControlR.Web.Client.Components.Pages;

public partial class Users : ComponentBase, IDisposable
{
  private readonly Dictionary<string, SortDefinition<InviteResponseDto>> _inviteSortDefinitions = new()
  {
    ["CreatedAt"] = new SortDefinition<InviteResponseDto>(
      SortBy: nameof(InviteResponseDto.CreatedAt),
      Descending: false,
      Index: 0,
      SortFunc: x => x.CreatedAt)
  };
  private readonly Dictionary<string, SortDefinition<UserResponseDto>> _sortDefinitions = new()
  {
    ["UserName"] = new SortDefinition<UserResponseDto>(
      SortBy: nameof(UserResponseDto.UserName),
      Descending: false,
      Index: 0,
      SortFunc: x => x.UserName)
  };

  private Guid? _currentUserId;
  private bool _inviteLoading;
  private string _inviteSearchString = string.Empty;
  private IDisposable? _inviteStoreSubscription;
  private bool _isSsoEnabled;
  private bool _loading;
  private string _searchString = string.Empty;
  private Guid? _tenantId;
  private IEnumerable<UserResponseDto> _users = [];

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IClipboardManager ClipboardManager { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Inject]
  public required IDialogService DialogService { get; init; }

  [Inject]
  public required IInviteStore InviteStore { get; init; }

  [Inject]
  public required IPublicServerSettingsProvider PublicServerSettings { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  private Func<InviteResponseDto, bool> InviteQuickFilter => invite =>
    string.IsNullOrWhiteSpace(_inviteSearchString) ||
    (invite.InviteeEmail?.Contains(_inviteSearchString, StringComparison.OrdinalIgnoreCase) ?? false);
  private Func<UserResponseDto, bool> QuickFilter => user =>
  {
    if (string.IsNullOrWhiteSpace(_searchString))
    {
      return true;
    }

    return (user.UserName?.Contains(_searchString, StringComparison.OrdinalIgnoreCase) ?? false) ||
           (user.Email?.Contains(_searchString, StringComparison.OrdinalIgnoreCase) ?? false) ||
           (user.DisplayName?.Contains(_searchString, StringComparison.OrdinalIgnoreCase) ?? false);
  };

  public void Dispose()
  {
    _inviteStoreSubscription?.Dispose();
  }

  protected override async Task OnInitializedAsync()
  {
    var state = await AuthState.GetAuthenticationStateAsync();
    if (state.User.TryGetUserId(out var currentUserId))
    {
      _currentUserId = currentUserId;
    }

    if (state.User.TryGetTenantId(out var tenantId))
    {
      _tenantId = tenantId;
    }

    _isSsoEnabled = (await PublicServerSettings.GetPublicServerSettings()).IsSsoEnabled;

    await Refresh();

    if (!_isSsoEnabled)
    {
      _inviteLoading = true;
      _inviteStoreSubscription = InviteStore.RegisterChangeHandler(this, HandleInviteStoreChanged);
      await InviteStore.Refresh();
      _inviteLoading = false;
    }
  }

  private async Task CopyId(Guid id)
  {
    await ClipboardManager.SetText(id.ToString());
    Snackbar.Add("Copied to clipboard", Severity.Success);
  }

  private async Task CopyInviteUrl(Uri inviteUrl)
  {
    try
    {
      await ClipboardManager.SetText(inviteUrl.ToString());
      Snackbar.Add("Copied to clipboard", Severity.Success);
    }
    catch (Exception)
    {
      Snackbar.Add("Error while copying invite URL to clipboard", Severity.Error);
    }
  }

  private async Task DeleteInvite(InviteResponseDto dto)
  {
    var confirmed = await DialogService.ShowMessageBoxAsync(
      "Confirm Delete",
      "Are you sure you want to delete this invitation and user?",
      yesText: "Yes",
      noText: "No");

    if (!confirmed.GetValueOrDefault())
    {
      return;
    }

    if (_tenantId is not { } tenantId)
    {
      Snackbar.Add(ClaimsPrincipalExtensions.NoTenantMessage, Severity.Error);
      return;
    }

    var deleteResult = await ControlrApi.V1.Invites.DeleteInvite(dto.Id, tenantId);
    if (!deleteResult.IsSuccess)
    {
      Snackbar.Add(deleteResult.Reason, Severity.Error);
      return;
    }

    await InviteStore.Remove(dto.Id);
    Snackbar.Add("Invite deleted", Severity.Success);
  }

  private async Task DeleteUser(UserResponseDto user)
  {
    var confirmed = await DialogService.ShowMessageBoxAsync(
      "Delete User",
      $"Are you sure you want to delete \"{user.UserName}\"? This will permanently remove the user and all of their access.",
      "Delete", "Cancel");

    if (!confirmed.GetValueOrDefault())
    {
      return;
    }

    if (_tenantId is not { } tenantId)
    {
      Snackbar.Add(ClaimsPrincipalExtensions.NoTenantMessage, Severity.Error);
      return;
    }

    var result = await ControlrApi.V1.Users.DeleteUser(user.Id, tenantId);
    if (!result.IsSuccess)
    {
      Snackbar.Add(result.Reason, Severity.Error);
      return;
    }

    Snackbar.Add("User deleted", Severity.Success);
    await Refresh();
  }

  private async Task EditPermissions(UserResponseDto user)
  {
    var parameters = new DialogParameters<PermissionAssignmentPanelDialog>
    {
      { x => x.PrincipalKind, PermissionPrincipalKind.User },
      { x => x.PrincipalId, user.Id }
    };

    await DialogService.ShowAsync<PermissionAssignmentPanelDialog>(
      $"Permissions: {user.UserName ?? user.Email ?? user.Id.ToString()}",
      parameters,
      PermissionAssignmentPanelDialog.DefaultOptions);
  }

  private async Task HandleInviteStoreChanged()
  {
    await InvokeAsync(StateHasChanged);
  }

  private async Task OpenCreateDialog()
  {
    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.Small };
    var dialog = await DialogService.ShowAsync<CreateInviteDialog>("Create User", options);
    var result = await dialog.Result;

    if (result is null || result.Canceled || result.Data is not string email)
    {
      return;
    }

    if (_tenantId is not { } tenantId)
    {
      Snackbar.Add(ClaimsPrincipalExtensions.NoTenantMessage, Severity.Error);
      return;
    }

    if (_isSsoEnabled)
    {
      // Under single sign-on Create pre-provisions a passwordless account the provider claims
      // on first sign-in, so the admin can set permissions before then.
      var preProvision = await ControlrApi.V1.Users.CreateUser(
        tenantId, new CreateUserRequestDto(email, email, null, null));
      if (!preProvision.IsSuccess)
      {
        Snackbar.Add(preProvision.Reason, Severity.Error);
        return;
      }

      Snackbar.Add("User created", Severity.Success);
      await Refresh();
      return;
    }

    var createResult = await ControlrApi.V1.Invites.CreateInvite(tenantId, new CreateInviteRequestDto(email));
    if (!createResult.IsSuccess)
    {
      Snackbar.Add(createResult.Reason, Severity.Error);
      return;
    }

    Snackbar.Add("Invite created", Severity.Success);
    await InviteStore.Refresh();
  }

  private async Task Refresh()
  {
    _loading = true;
    StateHasChanged();

    try
    {
      if (_tenantId is not { } tenantId)
      {
        Snackbar.Add(ClaimsPrincipalExtensions.NoTenantMessage, Severity.Error);
        return;
      }

      var result = await ControlrApi.V1.Users.GetAllUsers(tenantId);
      if (result.IsSuccess)
      {
        _users = result.Value.Items;
      }
      else
      {
        Snackbar.Add(result.Reason, Severity.Error);
      }
    }
    finally
    {
      _loading = false;
      StateHasChanged();
    }
  }

  private async Task RefreshInvites()
  {
    await InviteStore.Refresh();
  }

  private string TruncateId(Guid id)
  {
    return $"{id.ToString()[..8]}...";
  }
}