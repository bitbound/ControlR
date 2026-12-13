namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;

public class InstallerKeyUsagesResponseDto
{
  /// <summary>
  /// The number of days of usage history the server returned. Null means every usage the server
  /// still stores is included, which is the case for a key limited by uses.
  /// </summary>
  public int? HistoryDays { get; set; }

  public IReadOnlyList<InstallerKeyUsageDto> Items { get; set; } = [];
}
