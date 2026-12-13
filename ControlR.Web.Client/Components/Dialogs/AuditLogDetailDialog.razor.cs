using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.AuditLogs;

namespace ControlR.Web.Client.Components.Dialogs;

/// <summary>
/// One audit entry with its before and after snapshots, read from the detail route when the dialog
/// opens so the grid never carries script bodies.
/// </summary>
public partial class AuditLogDetailDialog : ComponentBase
{
  private IReadOnlyList<LineDiff.Line> _diff = [];
  private AuditLogDetailDto? _entry;
  private bool _loading = true;

  [Parameter]
  public required Guid AuditLogId { get; set; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [CascadingParameter]
  public required IMudDialogInstance MudDialog { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  protected override async Task OnInitializedAsync()
  {
    try
    {
      var result = await ControlrApi.V1.AuditLogs.GetAuditLogDetail(AuditLogId);

      if (!result.IsSuccess)
      {
        Snackbar.Add($"Could not load the audit entry. {result.Reason}", Severity.Error);
        return;
      }

      _entry = result.Value;
      _diff = LineDiff.Compute(ReadContent(_entry.BeforeJson), ReadContent(_entry.AfterJson));
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not load the audit entry. {ex.Message}", Severity.Error);
    }
    finally
    {
      _loading = false;
    }
  }

  private static string LineClass(LineDiff.LineKind kind) => kind switch
  {
    LineDiff.LineKind.Added => "diff-line diff-added",
    LineDiff.LineKind.Removed => "diff-line diff-removed",
    _ => "diff-line"
  };

  private static string? ReadContent(string? json)
  {
    if (string.IsNullOrWhiteSpace(json))
    {
      return null;
    }

    using var document = JsonDocument.Parse(json);

    return document.RootElement.TryGetProperty("content", out var content) &&
      content.ValueKind == JsonValueKind.String
        ? content.GetString()
        : null;
  }

  private void Close() => MudDialog.Close();
}
