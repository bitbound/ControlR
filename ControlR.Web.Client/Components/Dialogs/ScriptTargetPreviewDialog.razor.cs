using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Libraries.Api.Contracts.FilterSort;

namespace ControlR.Web.Client.Components.Dialogs;

/// <summary>
/// The devices a schedule's current targets reach, read from the server so the preview and the dispatch
/// use the same expansion. Works on unsaved edits.
/// </summary>
public partial class ScriptTargetPreviewDialog : ComponentBase
{
  private const int PageSize = 50;

  private List<ScriptTargetPreviewDeviceDto> _devices = [];
  private bool _loading = true;
  private int _page = 1;
  private int _total;

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Parameter]
  public FilterMatchMode TargetFilterMatchMode { get; set; } = FilterMatchMode.All;

  [Parameter]
  public required IReadOnlyList<ScriptScheduleTargetDto> Targets { get; set; }

  [Parameter]
  public required Guid TenantId { get; set; }

  private int PageCount => Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize));

  protected override async Task OnInitializedAsync()
  {
    await Load();
  }

  private void Close() => MudDialog.Close(DialogResult.Ok(true));

  private async Task Load()
  {
    _loading = true;
    StateHasChanged();

    try
    {
      var result = await ControlrApi.V1.ScriptSchedules.PreviewTargets(
        TenantId,
        new ScriptTargetPreviewRequestDto(
          Targets,
          TargetFilterMatchMode,
          _page - 1,
          PageSize));

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        MudDialog.Close(DialogResult.Cancel());
        return;
      }

      _devices = [.. result.Value.Devices];
      _total = result.Value.TotalDevices;
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not preview targets. {ex.Message}", Severity.Error);
      MudDialog.Close(DialogResult.Cancel());
    }
    finally
    {
      _loading = false;
      StateHasChanged();
    }
  }

  private async Task OnPageChanged(int page)
  {
    _page = page;
    await Load();
  }
}
