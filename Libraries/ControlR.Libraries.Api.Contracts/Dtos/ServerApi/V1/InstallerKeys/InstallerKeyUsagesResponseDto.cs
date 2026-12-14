namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;

public class InstallerKeyUsagesResponseDto
{
  /// <summary>
  /// The number of days of usage history the server returned. Null means retention is disabled.
  /// </summary>
  public int? HistoryDays { get; set; }

  public IReadOnlyList<InstallerKeyUsageDto> Items { get; set; } = [];

  public int Page { get; set; }

  public int PageSize { get; set; }

  public int TotalItems { get; set; }
}
