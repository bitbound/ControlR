namespace ControlR.Web.Client.Helpers;

/// <summary>
/// Compares two texts line by line for the audit detail dialog. A script body can be very large, so
/// past a cell budget the comparison is abandoned and the caller says the diff is too large.
/// </summary>
public static class LineDiff
{
  private const int MaxTableCells = 1_000_000;

  public static IReadOnlyList<Line>? Compute(string? before, string? after)
  {
    var left = SplitLines(before);
    var right = SplitLines(after);

    return (long)left.Length * right.Length > MaxTableCells
      ? null
      : LongestCommonSubsequenceDiff(left, right);
  }

  private static void AppendRemainder(List<Line> lines, string[] source, int start, LineKind kind)
  {
    for (var i = start; i < source.Length; i++)
    {
      lines.Add(new Line(kind, source[i]));
    }
  }

  private static IReadOnlyList<Line> LongestCommonSubsequenceDiff(string[] left, string[] right)
  {
    var lengths = new int[left.Length + 1, right.Length + 1];

    for (var i = left.Length - 1; i >= 0; i--)
    {
      for (var j = right.Length - 1; j >= 0; j--)
      {
        lengths[i, j] = left[i] == right[j]
          ? lengths[i + 1, j + 1] + 1
          : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
      }
    }

    var lines = new List<Line>();
    int x = 0;
    int y = 0;

    while (x < left.Length && y < right.Length)
    {
      if (left[x] == right[y])
      {
        lines.Add(new Line(LineKind.Unchanged, left[x]));
        x++;
        y++;
      }
      else if (lengths[x + 1, y] >= lengths[x, y + 1])
      {
        lines.Add(new Line(LineKind.Removed, left[x]));
        x++;
      }
      else
      {
        lines.Add(new Line(LineKind.Added, right[y]));
        y++;
      }
    }

    AppendRemainder(lines, left, x, LineKind.Removed);
    AppendRemainder(lines, right, y, LineKind.Added);

    return lines;
  }

  private static string[] SplitLines(string? text) =>
    string.IsNullOrEmpty(text)
      ? []
      : text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

  public enum LineKind
  {
    Unchanged,
    Added,
    Removed
  }

  public readonly record struct Line(LineKind Kind, string Text);
}
