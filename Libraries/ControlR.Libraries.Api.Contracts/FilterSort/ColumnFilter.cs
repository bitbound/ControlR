using System.Diagnostics.CodeAnalysis;

namespace ControlR.Libraries.Api.Contracts.FilterSort;

// DeviceColumnFilter is a published V1 schema, so this shape ships beside it rather than replacing it.
public class ColumnFilter
{
  public string? Operator { get; set; }
  public string? PropertyName { get; set; }
  public string? Value { get; set; }

  [MemberNotNullWhen(true, nameof(PropertyName), nameof(Operator))]
  public bool Validate()
  {
    if (string.IsNullOrWhiteSpace(PropertyName) ||
        string.IsNullOrWhiteSpace(Operator))
    {
      return false;
    }

    return true;
  }
}
