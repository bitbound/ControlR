using System.ComponentModel.DataAnnotations;
using ControlR.Libraries.Api.Contracts.FilterSort;

namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

public class ScriptRunResultSearchRequestDto
{
  public IReadOnlyList<ColumnFilter>? FilterDefinitions { get; set; }

  [Range(0, int.MaxValue)]
  public int Page { get; set; }

  [Range(1, int.MaxValue)]
  public int PageSize { get; set; } = 25;
  public string? SearchText { get; set; }
  public IReadOnlyList<ColumnSort>? SortDefinitions { get; set; }
}
