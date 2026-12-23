using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Customers;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;

namespace ControlR.Web.Client.Components.Shared;

public partial class DeviceOverviewGrid
{
  private string? _aliasValue;
  private bool _canEditCustomer;
  private List<CustomerDto> _customers = [];
  private Guid _editDeviceId;
  private bool _isEditingAlias;
  private bool _isEditingCustomer;
  private bool _isSavingAlias;
  private bool _isSavingCustomer;
  private CustomerDto? _selectedCustomer;
  private Guid _tenantId;

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IClipboardManager ClipboardManager { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Parameter]
  [EditorRequired]
  public required InternalDtos.DeviceResponseDto Device { get; init; }

  [Inject]
  public required IDeviceStore DeviceStore { get; init; }

  [Inject]
  public required ILogger<DeviceOverviewGrid> Logger { get; init; }

  [CascadingParameter]
  public required Palette Palette { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Inject]
  public required IHubConnection<IViewerHub> ViewerHub { get; init; }

  protected override async Task OnInitializedAsync()
  {
    _aliasValue = Device.Alias;

    var authState = await AuthState.GetAuthenticationStateAsync();
    _canEditCustomer = authState.User.HasClientPolicy(PolicyNames.RequireCustomersRead)
      && authState.User.HasClientPolicy(PolicyNames.RequireCustomersWrite)
      && authState.User.TryGetTenantId(out _tenantId);

    await base.OnInitializedAsync();
  }

  protected override void OnParametersSet()
  {
    // A reused instance can be handed a different device, so abandon an edit that belongs to another one.
    if ((!_isEditingAlias && !_isEditingCustomer) || _editDeviceId != Device.Id)
    {
      _isEditingAlias = false;
      _isEditingCustomer = false;
      _aliasValue = Device.Alias;
      _selectedCustomer = null;
    }
    base.OnParametersSet();
  }

  private static List<ChartSeries<double>> GetDriveChartSeries(Drive drive)
  {
    var usedSpace = drive.TotalSize - drive.FreeSpace;
    var freeSpace = drive.FreeSpace;
    return
    [
      new ChartSeries<double>
      {
        Data = new List<double> { usedSpace, freeSpace }
      }
    ];
  }

  private static string? ValidateAlias(string? value)
  {
    if (value is not null && value.Length > 100)
    {
      return "Alias must be 100 characters or fewer.";
    }

    return null;
  }

  private void CancelEditAlias()
  {
    _isEditingAlias = false;
    _aliasValue = Device.Alias;
  }

  private void CancelEditCustomer()
  {
    _isEditingCustomer = false;
    _selectedCustomer = null;
  }

  private async Task CopyDeviceId()
  {
    try
    {
      await ClipboardManager.SetText(Device.Id.ToString());
      Snackbar.Add("Device ID copied to clipboard.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Failed to copy: {ex.Message}", Severity.Error);
    }
  }

  private async Task CopyMachineUuid()
  {
    if (Device.MachineUuid is not { } machineUuid)
    {
      return;
    }

    try
    {
      await ClipboardManager.SetText(machineUuid);
      Snackbar.Add("Machine UUID copied to clipboard.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Failed to copy: {ex.Message}", Severity.Error);
    }
  }

  private string GetCurrentUsersDisplay()
  {
    if (Device.CurrentUsers == null || Device.CurrentUsers.Count == 0)
    {
      return "No active users";
    }

    if (Device.CurrentUsers.Count == 1)
    {
      return Device.CurrentUsers[0];
    }

    var currentUser = Device.CurrentUsers[0];
    var additionalUsersCount = Device.CurrentUsers.Count - 1;
    return $"{currentUser} and {additionalUsersCount} more";
  }

  private CustomerDto? GetDeviceCustomer()
  {
    return Device.CustomerId is { } customerId
      ? new CustomerDto(customerId, Device.CustomerName ?? string.Empty, null, null, default, 0)
      : null;
  }

  private string GetUsedStorageDisplay()
  {
    var usedStorageGB = Device.UsedStorage.ToString("N0");
    var usedStoragePercent = (Device.UsedStoragePercent * 100).ToString("N2");
    return $"{usedStorageGB} GB ({usedStoragePercent}%)";
  }

  private async Task HandleAliasKeyDown(KeyboardEventArgs e)
  {
    if (e.Key == "Enter")
    {
      await SaveAlias();
    }
    else if (e.Key == "Escape")
    {
      CancelEditAlias();
    }
  }

  private async Task LoadCustomers()
  {
    try
    {
      var result = await ControlrApi.V1.Customers.GetAllCustomers(_tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add("Failed to load customers.", Severity.Error);
        return;
      }

      _customers = [.. result.Value.Items];
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to load customers for tenant {TenantId}.", _tenantId);
      Snackbar.Add("Failed to load customers.", Severity.Error);
    }
  }

  private async Task SaveAlias()
  {
    _isSavingAlias = true;

    try
    {
      var request = new InternalDtos.UpdateDeviceAliasRequestDto(Device.Id, _aliasValue);
      var result = await ControlrApi.Internal.Devices.UpdateDeviceAlias(request);

      if (result.IsSuccess)
      {
        var updatedDevice = result.Value;
        await DeviceStore.AddOrUpdate(updatedDevice);
        _aliasValue = updatedDevice.Alias;
        var refreshResult = await ViewerHub.Server.RefreshDeviceInfo2(new(Device.Id));
        if (!refreshResult.IsSuccess)
        {
          Logger.LogWarning("Failed to refresh device info after alias update for {DeviceId}: {Reason}", Device.Id, refreshResult.Reason);
        }
        Snackbar.Add("Alias updated.", Severity.Success);
        _isEditingAlias = false;
      }
      else
      {
        Snackbar.Add("Failed to update alias.", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to update alias for device {DeviceId}.", Device.Id);
      Snackbar.Add("Failed to update alias.", Severity.Error);
    }
    finally
    {
      _isSavingAlias = false;
      await InvokeAsync(StateHasChanged);
    }
  }

  private async Task SaveCustomer()
  {
    if (_selectedCustomer?.Id == Device.CustomerId)
    {
      _isEditingCustomer = false;
      return;
    }

    _isSavingCustomer = true;

    try
    {
      ApiResult result;
      if (_selectedCustomer is { } customer)
      {
        result = await ControlrApi.V1.Customers.AssignCustomerDevices(
          customer.Id,
          _tenantId,
          new AssignCustomerDevicesRequestDto([Device.Id], []));
      }
      else if (Device.CustomerId is { } currentCustomerId)
      {
        result = await ControlrApi.V1.Customers.AssignCustomerDevices(
          currentCustomerId,
          _tenantId,
          new AssignCustomerDevicesRequestDto([], [Device.Id]));
      }
      else
      {
        _isEditingCustomer = false;
        return;
      }

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      var updatedDevice = Device with
      {
        CustomerId = _selectedCustomer?.Id,
        CustomerName = _selectedCustomer?.Name
      };
      await DeviceStore.AddOrUpdate(updatedDevice);

      var refreshResult = await ViewerHub.Server.RefreshDeviceInfo2(new(Device.Id));
      if (!refreshResult.IsSuccess)
      {
        Logger.LogWarning("Failed to refresh device info after customer update for {DeviceId}: {Reason}", Device.Id, refreshResult.Reason);
      }

      Snackbar.Add("Customer updated.", Severity.Success);
      _isEditingCustomer = false;
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to update customer for device {DeviceId}.", Device.Id);
      Snackbar.Add("Failed to update customer.", Severity.Error);
    }
    finally
    {
      _isSavingCustomer = false;
      await InvokeAsync(StateHasChanged);
    }
  }

  private Task<IEnumerable<CustomerDto>> SearchCustomers(string searchText, CancellationToken cancellationToken)
  {
    if (string.IsNullOrWhiteSpace(searchText))
    {
      return Task.FromResult<IEnumerable<CustomerDto>>(_customers);
    }

    return Task.FromResult<IEnumerable<CustomerDto>>(
      _customers.Where(x => x.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase)));
  }

  private void StartEditAlias()
  {
    _editDeviceId = Device.Id;
    _isEditingAlias = true;
  }

  private async Task StartEditCustomer()
  {
    _editDeviceId = Device.Id;
    _selectedCustomer = GetDeviceCustomer();
    _isEditingCustomer = true;
    await LoadCustomers();
  }
}
