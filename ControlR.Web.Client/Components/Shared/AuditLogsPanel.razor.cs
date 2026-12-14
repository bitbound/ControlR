using Microsoft.AspNetCore.Components.Authorization;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

namespace ControlR.Web.Client.Components.Shared;

public partial class AuditLogsPanel
{
  private string? _actionTypeFilter;
  private string? _actorTypeFilter;
  private Guid _callerTenantId;
  private DateTime? _fromDate;
  private bool _hasTenantContext;
  private bool _isLoading;
  private string _searchText = string.Empty;
  private Guid? _selectedTenantId;
  private MudTable<AuditLogDto>? _table;
  private string? _targetTypeFilter;
  private TenantSummaryDto[] _tenants = [];
  private DateTime? _toDate;

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Inject]
  public required IDialogService DialogService { get; init; }

  [Inject]
  public required ILogger<AuditLogsPanel> Logger { get; init; }

  [Parameter]
  public bool ShowTenantFilter { get; set; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  /// <summary>
  /// Pins the grid to one target, which is how the script and schedule pages show their history.
  /// </summary>
  [Parameter]
  public Guid? TargetId { get; set; }

  [Parameter]
  public string? TargetType { get; set; }

  protected override async Task OnInitializedAsync()
  {
    _targetTypeFilter = TargetType;

    if (await AuthState.GetTenantId(Snackbar) is not { } callerTenantId)
    {
      return;
    }

    _callerTenantId = callerTenantId;
    _hasTenantContext = true;
    await LoadTenants();
  }

  private static string FormatId(Guid? id) =>
    id is { } value ? value.ToString("D") : "—";

  // A tenant created with the bootstrap admin or with a user account has no name. The API
  // reports that as an empty string, so the id stands in for the missing name.
  private static string FormatTenantName(TenantSummaryDto tenant) =>
    string.IsNullOrWhiteSpace(tenant.Name) ? tenant.Id.ToString() : tenant.Name;

  private static IEnumerable<string> SearchVocabulary(IReadOnlyList<string> values, string query) =>
    string.IsNullOrWhiteSpace(query)
      ? values
      : values.Where(x => x.Contains(query, StringComparison.OrdinalIgnoreCase));

  private async Task ApplyFilters()
  {
    if (_table is null)
    {
      return;
    }

    await _table.ReloadServerData();
  }

  private string GetTenantName(Guid? tenantId)
  {
    // Tenant-scoped rows always carry OwningTenantId. The server-scoped rows live behind a
    // separate endpoint this panel never calls.
    if (tenantId is null)
    {
      return "—";
    }

    var tenant = _tenants.FirstOrDefault(x => x.Id == tenantId.Value);
    return tenant is null ? tenantId.Value.ToString() : FormatTenantName(tenant);
  }

  private async Task<TableData<AuditLogDto>> LoadTableData(
    TableState state, CancellationToken cancellationToken)
  {
    if (!_hasTenantContext)
    {
      return new TableData<AuditLogDto> { Items = [], TotalItems = 0 };
    }

    _isLoading = true;
    try
    {
      var result = await ControlrApi.V1.AuditLogs.GetAuditLogs(
        tenantId: _selectedTenantId ?? _callerTenantId,
        page: state.Page,
        pageSize: state.PageSize,
        actionType: string.IsNullOrWhiteSpace(_actionTypeFilter) ? null : _actionTypeFilter.Trim(),
        actorType: string.IsNullOrWhiteSpace(_actorTypeFilter) ? null : _actorTypeFilter.Trim(),
        targetType: string.IsNullOrWhiteSpace(_targetTypeFilter) ? null : _targetTypeFilter.Trim(),
        targetId: TargetId,
        searchText: string.IsNullOrWhiteSpace(_searchText) ? null : _searchText.Trim(),
        from: _fromDate is { } from ? new DateTimeOffset(from) : null,
        to: _toDate is { } to ? new DateTimeOffset(to).AddDays(1) : null,
        cancellationToken: cancellationToken);

      if (!result.IsSuccess)
      {
        Snackbar.Add($"Failed to load audit logs: {result.Reason}", Severity.Error);
        return new TableData<AuditLogDto> { Items = [], TotalItems = 0 };
      }

      return new TableData<AuditLogDto>
      {
        Items = result.Value.Items,
        TotalItems = result.Value.TotalItems
      };
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error loading audit logs.");
      Snackbar.Add($"Error loading audit logs: {ex.Message}", Severity.Error);
      return new TableData<AuditLogDto> { Items = [], TotalItems = 0 };
    }
    finally
    {
      _isLoading = false;
    }
  }

  private async Task LoadTenants()
  {
    try
    {
      var result = await ControlrApi.V1.Tenants.GetAllTenants();
      if (result.IsSuccess)
      {
        _tenants = [.. result.Value.Items];
      }
    }
    catch (Exception ex)
    {
      Logger.LogDebug(ex, "Tenant list unavailable; hiding tenant filter.");
    }
  }

  private async Task Refresh()
  {
    if (_table is null)
    {
      return;
    }

    await _table.ReloadServerData();
    Snackbar.Add("Audit logs refreshed", Severity.Success);
  }

  private Task<IEnumerable<string>> SearchActionTypes(string query, CancellationToken cancellationToken) =>
    Task.FromResult(SearchVocabulary(AuditLogVocabulary.ActionTypes, query));

  private Task<IEnumerable<string>> SearchTargetTypes(string query, CancellationToken cancellationToken) =>
    Task.FromResult(SearchVocabulary(AuditLogVocabulary.TargetTypes, query));

  private async Task ShowDetail(AuditLogDto item)
  {
    var parameters = new DialogParameters<AuditLogDetailDialog>
    {
      { x => x.AuditLogId, item.Id }
    };

    var options = new DialogOptions
    {
      FullWidth = true,
      MaxWidth = MaxWidth.Large
    };

    await DialogService.ShowAsync<AuditLogDetailDialog>("Audit entry", parameters, options);
  }
}
