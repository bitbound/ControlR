using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PermissionAssignments;

namespace ControlR.Web.Client.Components.Dialogs;

public partial class PermissionAssignmentDialog : ComponentBase
{
  private IReadOnlyList<PermissionCatalogEntryDto> _catalog = [];
  private PermissionEffect _effect = PermissionEffect.Allow;
  private bool _isEnabled = true;
  private string _notes = string.Empty;
  private string _permissionName = string.Empty;
  private Guid? _scopeId;
  private PermissionScopeKind _scopeKind = PermissionScopeKind.Tenant;
  private PermissionCatalogEntryDto? _selectedPermission;

  public static DialogOptions DefaultOptions => new()
  {
    BackdropClick = false
  };

  [Parameter]
  public ServiceAccountKind AccountKind { get; set; } = ServiceAccountKind.Tenant;

  /// <summary>
  /// When false, the Server scope kind is hidden from the scope dropdown so callers without
  /// <see cref="PermissionNames.ServerPermissionsWrite"/> cannot select it. The server remains
  /// authoritative — <c>PermissionAssignmentManager.ValidateWriteAuthority</c> rejects
  /// Server-scope writes at the API boundary regardless.
  /// </summary>
  [Parameter]
  public bool CanManageServerScope { get; set; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Parameter]
  public PermissionAssignmentDto? ExistingAssignment { get; set; }

  [Inject]
  public required ILogger<PermissionAssignmentDialog> Logger { get; init; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Inject]
  public required IPermissionCatalogStore PermissionCatalogStore { get; init; }

  [Parameter]
  public required Guid PrincipalId { get; set; }

  [Parameter]
  public required PermissionPrincipalKind PrincipalKind { get; set; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Parameter]
  public required Guid TenantId { get; set; }

  private bool IsEdit => ExistingAssignment is not null;

  /// <summary>
  /// True when the target principal is a server-kind service account.
  /// </summary>
  private bool PrincipalAllowsServerScope =>
    PrincipalKind == PermissionPrincipalKind.ServiceAccount &&
    AccountKind == ServiceAccountKind.Server;

  /// <summary>
  /// The picker's bound value, wrapping <see cref="_selectedPermission"/> as a selectable row. It is
  /// not a one-way parameter on the autocomplete, so the row is rebuilt here rather than stored; value
  /// equality on the record makes it match the dropdown's own row.
  /// </summary>
  private PermissionPickerRow? SelectedPickerRow =>
    _selectedPermission is { } entry ? PermissionPickerRow.ForEntry(DisplayOf(entry), entry) : null;

  protected override async Task OnInitializedAsync()
  {
    if (PermissionCatalogStore.Items.Count == 0)
    {
      await PermissionCatalogStore.Refresh();
    }

    // Server-only permissions have no assignable scope without server authority, so hide them.
    _catalog = CanManageServerScope
      ? PermissionCatalogStore.Items
      : [.. PermissionCatalogStore.Items.Where(HasNonServerScope)];

    if (ExistingAssignment is { } existing)
    {
      _permissionName = existing.PermissionName;
      _selectedPermission = _catalog.FirstOrDefault(p => p.Name == existing.PermissionName);
      _effect = existing.Effect;
      _notes = existing.Notes ?? string.Empty;
      _isEnabled = existing.IsEnabled;

      if (_selectedPermission is null)
      {
        // Keep the grant's scope. The permission may be hidden by a disabled feature rather than
        // deleted, and resetting to tenant-wide here would silently widen it. The server re-validates
        // the preserved scope against the full catalog on save.
        Snackbar.Add($"The permission '{existing.PermissionName}' is not currently listed in the catalog. Its existing scope is preserved.", Severity.Warning);
        _scopeKind = existing.ScopeKind;
        _scopeId = existing.ScopeId;
      }
      else if (!AvailableScopeKinds(_selectedPermission).Contains(existing.ScopeKind))
      {
        _scopeKind = BroadestAvailableScope(_selectedPermission);
        _scopeId = null;
        Snackbar.Add("The original scope kind is no longer valid for this permission and was reset.", Severity.Warning);
      }
      else
      {
        _scopeKind = existing.ScopeKind;
        _scopeId = existing.ScopeId;
      }
    }
  }

  private static string DisplayOf(PermissionCatalogEntryDto entry) => $"{entry.DisplayName} ({entry.Name})";

  private static bool HasNonServerScope(PermissionCatalogEntryDto entry) =>
    entry.AllowedScopeKinds.Any(static kind => kind != PermissionScopeKind.Server);

  private static string ScopeKindLabel(PermissionScopeKind scopeKind) => scopeKind switch
  {
    PermissionScopeKind.Server => "Server",
    PermissionScopeKind.Tenant => "Tenant",
    PermissionScopeKind.Device => "Device",
    PermissionScopeKind.DeviceGroup => "Device Group",
    PermissionScopeKind.CustomerTenant => "Customer",
    _ => scopeKind.ToString()
  };

  /// <summary>
  /// Returns the scope kinds available in the dropdown for the selected permission.
  /// <see cref="PermissionScopeKind.Server"/> is hidden when the caller lacks
  /// <see cref="PermissionNames.ServerPermissionsWrite"/>, or when the permission is
  /// resource-scoped and the target is not a server-kind service account.
  /// </summary>
  private IReadOnlyList<PermissionScopeKind> AvailableScopeKinds(PermissionCatalogEntryDto? entry) =>
    entry is null
      ? []
      : PermissionScopeSelection.AvailableScopeKinds(entry.AllowedScopeKinds, _effect, PrincipalAllowsServerScope, CanManageServerScope);

  /// <summary>
  /// Returns the broadest scope offered by <see cref="AvailableScopeKinds"/> for the selected
  /// permission, so the default selection never lands on a scope that is hidden.
  /// </summary>
  private PermissionScopeKind BroadestAvailableScope(PermissionCatalogEntryDto? entry) =>
    entry is null
      ? PermissionScopeKind.Tenant
      : PermissionScopeSelection.BroadestSelectable(entry.AllowedScopeKinds, _effect, PrincipalAllowsServerScope, CanManageServerScope);

  private void Cancel() => MudDialog.Cancel();

  private void HandleEffectChanged(PermissionEffect effect)
  {
    _effect = effect;

    if (_selectedPermission is { } entry && !AvailableScopeKinds(entry).Contains(_scopeKind))
    {
      _scopeKind = BroadestAvailableScope(entry);
      _scopeId = null;
    }
  }

  private void HandlePermissionRowChanged(PermissionPickerRow? row)
  {
    if (row is { IsHeader: true })
    {
      // A header cannot be clicked or arrowed into, so this guard only backstops a stray programmatic
      // selection. Leaving the current permission and scope untouched is the correct no-op.
      return;
    }

    _selectedPermission = row?.Entry;
    _permissionName = row?.Entry?.Name ?? string.Empty;
    _scopeKind = BroadestAvailableScope(row?.Entry);
    _scopeId = null;
  }

  /// <summary>
  /// Builds the grouped dropdown: a category header above each run of matching entries. Each entry
  /// carries its own header text, so <see cref="PermissionGrouping"/> only has to group. MudBlazor
  /// swallows anything thrown out of a <see cref="MudAutocomplete{T}.SearchFunc"/> and leaves the
  /// dropdown empty, so nothing here may escape.
  /// </summary>
  private async Task<IEnumerable<PermissionPickerRow>> SearchPermissionRows(
    string query,
    CancellationToken cancellationToken)
  {
    await Task.CompletedTask;

    try
    {
      var matches = string.IsNullOrWhiteSpace(query)
        ? _catalog
        : [.. _catalog.Where(p =>
          p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
          p.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))];

      var rows = new List<PermissionPickerRow>();
      foreach (var group in PermissionGrouping.GroupForDisplay(matches))
      {
        rows.Add(PermissionPickerRow.Header(group.Label));

        foreach (var entry in group.Entries)
        {
          rows.Add(PermissionPickerRow.ForEntry(DisplayOf(entry), entry));
        }
      }

      return rows;
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to build the permission picker rows.");
      Snackbar.Add("Failed to list permissions.", Severity.Error);
      return [];
    }
  }

  private async Task Submit()
  {
    if (string.IsNullOrWhiteSpace(_permissionName))
    {
      Snackbar.Add("Permission name is required", Severity.Error);
      return;
    }

    if ((_scopeKind is PermissionScopeKind.Device 
          or PermissionScopeKind.DeviceGroup 
          or PermissionScopeKind.CustomerTenant 
          or PermissionScopeKind.UserGroup) && _scopeId is null)
    {
      Snackbar.Add("Select a scope target", Severity.Error);
      return;
    }

    if (ExistingAssignment is { } existing)
    {
      try
      {
        var updateRequest = new UpdatePermissionAssignmentRequestDto(
          _permissionName,
          _effect,
          _scopeKind,
          _scopeId,
          string.IsNullOrWhiteSpace(_notes) ? null : _notes,
          _isEnabled);

        var result = await ControlrApi.V1.PermissionAssignments.Update(existing.Id, TenantId, updateRequest);
        if (!result.IsSuccess)
        {
          Snackbar.Add(result.Reason, Severity.Error);
          return;
        }

        Snackbar.Add("Assignment updated", Severity.Success);
        MudDialog.Close(DialogResult.Ok(true));
      }
      catch (Exception ex)
      {
        Logger.LogError(ex, "Failed to update permission assignment {AssignmentId}.", existing.Id);
        Snackbar.Add("Failed to update the assignment.", Severity.Error);
      }
      return;
    }

    try
    {
      var createRequest = new CreatePermissionAssignmentRequestDto(
        PrincipalKind,
        PrincipalId,
        _permissionName,
        _effect,
        _scopeKind,
        _scopeId,
        string.IsNullOrWhiteSpace(_notes) ? null : _notes,
        _isEnabled);

      var createResult = await ControlrApi.V1.PermissionAssignments.Create(TenantId, createRequest);
      if (!createResult.IsSuccess)
      {
        Snackbar.Add(createResult.Reason, Severity.Error);
        return;
      }

      Snackbar.Add("Assignment created", Severity.Success);
      MudDialog.Close(DialogResult.Ok(true));
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to create permission assignment for principal {PrincipalId}.", PrincipalId);
      Snackbar.Add("Failed to create the assignment.", Severity.Error);
    }
  }
}
