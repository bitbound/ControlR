namespace ControlR.Web.Client.Helpers;

/// <summary>
/// Compares two texts line by line for the audit detail dialog. A script body can be very large, so
/// past a cell budget the comparison table is skipped and only the common head and tail are trimmed.
/// </summary>
public static class LineDiff
{
  private const int MaxTableCells = 1_000_000;

  public static IReadOnlyList<Line> Compute(string? before, string? after)
  {
    var left = SplitLines(before);
    var right = SplitLines(after);

    return (long)left.Length * right.Length > MaxTableCells
      ? TrimmedDiff(left, right)
      : LongestCommonSubsequenceDiff(left, right);
  }

  private static void AppendRemainder(
    List<Line> lines,
    string[] source,
    int start,
    LineKind kind,
    int? end = null)
  {
    for (var i = start; i < (end ?? source.Length); i++)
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

  private static IReadOnlyList<Line> TrimmedDiff(string[] left, string[] right)
  {
    var head = 0;

    while (head < left.Length && head < right.Length && left[head] == right[head])
    {
      head++;
    }

    var tail = 0;

    while (tail < left.Length - head &&
      tail < right.Length - head &&
      left[left.Length - 1 - tail] == right[right.Length - 1 - tail])
    {
      tail++;
    }

    var lines = new List<Line>();

    for (var i = 0; i < head; i++)
    {
      lines.Add(new Line(LineKind.Unchanged, left[i]));
    }

    AppendRemainder(lines, left, head, LineKind.Removed, left.Length - tail);
    AppendRemainder(lines, right, head, LineKind.Added, right.Length - tail);

    for (var i = left.Length - tail; i < left.Length; i++)
    {
      lines.Add(new Line(LineKind.Unchanged, left[i]));
    }

    return lines;
  }

  public enum LineKind
  {
    Unchanged,
    Added,
    Removed
  }

  public readonly record struct Line(LineKind Kind, string Text);
}
