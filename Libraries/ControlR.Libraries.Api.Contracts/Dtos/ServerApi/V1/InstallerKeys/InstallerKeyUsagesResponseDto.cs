namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.InstallerKeys;

public class InstallerKeyUsagesResponseDto
{
  public int? HistoryDays { get; set; }

  public IReadOnlyList<InstallerKeyUsageDto> Items { get; set; } = [];

  public int Page { get; set; }

  public int PageSize { get; set; }

  public int TotalItems { get; set; }
}
