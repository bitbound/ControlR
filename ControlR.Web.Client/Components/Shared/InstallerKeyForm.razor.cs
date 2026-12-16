using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

namespace ControlR.Web.Client.Components.Shared;

public partial class InstallerKeyForm : ComponentBase
{
  private bool _autoDelete;
  private bool _creating;
  private string? _friendlyName;
  private DateTime? _inputExpirationDate;
  private TimeSpan? _inputExpirationTime;
  private bool _limitExpiration;
  private bool _limitUses;
  private bool _revokeAutoUninstalls;
  private bool _revokeBlocksAuth;
  private uint _totalUsesAllowed = 1;

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Parameter]
  public EventCallback<CreateInstallerKeyResponseDto> OnCreated { get; set; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Parameter]
  public Guid? TenantId { get; set; }

  [Inject]
  public required TimeProvider TimeProvider { get; init; }

  private DateTime MinExpirationDate => TimeProvider.GetLocalNow().Date;

  protected override void OnInitialized()
  {
    base.OnInitialized();
    SetDefaultExpiration();
  }

  private async Task CreateKey()
  {
    if (_creating)
    {
      return;
    }

    if (TenantId is not { } tenantId)
    {
      Snackbar.Add(ClaimsPrincipalExtensions.NoTenantMessage, Severity.Error);
      return;
    }

    uint? allowedUses = null;
    if (_limitUses)
    {
      if (_totalUsesAllowed < 1)
      {
        Snackbar.Add("Total uses must be greater than 0", Severity.Error);
        return;
      }

      allowedUses = _totalUsesAllowed;
    }

    DateTimeOffset? expiration = null;
    if (_limitExpiration)
    {
      if (_inputExpirationDate is null || _inputExpirationTime is null)
      {
        Snackbar.Add("Expiration date and time are required", Severity.Error);
        return;
      }

      expiration = _inputExpirationDate.Value
        .Add(_inputExpirationTime.Value)
        .ToDateTimeOffset();

      if (expiration < TimeProvider.GetLocalNow())
      {
        Snackbar.Add("Expiration date must be in the future", Severity.Error);
        return;
      }
    }

    var dto = new CreateInstallerKeyRequestDto(
      TenantId: tenantId,
      FriendlyName: _friendlyName,
      AllowedUses: allowedUses,
      Expiration: expiration,
      RevokeBlocksAuth: _revokeBlocksAuth,
      RevokeAutoUninstalls: _revokeAutoUninstalls,
      AutoDelete: _autoDelete);

    _creating = true;
    try
    {
      var createResult = await ControlrApi.V1.InstallerKeys.CreateInstallerKey(dto);
      if (!createResult.IsSuccess)
      {
        Snackbar.Add(createResult.Reason, Severity.Error);
        return;
      }

      await OnCreated.InvokeAsync(createResult.Value);
    }
    finally
    {
      _creating = false;
    }
  }

  private void SetDefaultExpiration()
  {
    // Pre-set the pickers an hour ahead so checking the lifetime box yields a valid default.
    var defaultExpiration = TimeProvider.GetLocalNow().AddHours(1);
    _inputExpirationDate = defaultExpiration.Date;
    _inputExpirationTime = defaultExpiration.TimeOfDay;
  }
}
