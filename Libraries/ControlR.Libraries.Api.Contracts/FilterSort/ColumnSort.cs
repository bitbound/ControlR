namespace ControlR.Libraries.Api.Contracts.FilterSort;

// DeviceColumnSort is a published V1 schema, so this shape ships beside it rather than replacing it.
public class ColumnSort
{
  public bool Descending { get; set; }
  public string? PropertyName { get; set; }
  public int SortOrder { get; set; }
}
