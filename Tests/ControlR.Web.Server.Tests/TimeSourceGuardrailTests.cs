namespace ControlR.Web.Server.Tests;

/// <summary>
/// Enforces the time convention. <see cref="TimeProvider"/> is registered as
/// <see cref="TimeProvider.System"/> for the whole server, so every service takes the clock from its
/// injected provider. Reading the wall clock directly makes the value unfixable by a test's fake, which
/// lets two stamps on one row come from different clocks.
/// </summary>
/// <remarks>
/// <para>
/// This is a source scan rather than an entry in <c>BannedSymbols.txt</c>, following
/// <see cref="RequestOriginGuardrailTests"/>. RS0030 is an error only under <c>Api/V1</c> because
/// <c>.editorconfig</c> keeps it silent elsewhere so the Internal routes' bare-string error shortcuts
/// stay allowed, and RS0030 carries one severity for the whole list. Widening it to the project would
/// ban those along with the clock reads.
/// </para>
/// </remarks>
public class TimeSourceGuardrailTests
{
  /// <summary>
  /// Files allowed to read the wall clock. The composition root is where the one real clock is built and
  /// handed to the container; everywhere else takes that instance from its injected provider.
  /// </summary>
  private static readonly string[] _allowList =
  [
    Path.Combine("Startup", "WebApplicationBuilderExtensions.cs"),
  ];

  private static readonly string[] _bannedPatterns =
  [
    "DateTimeOffset.UtcNow",
    "DateTimeOffset.Now",
    "DateTime.UtcNow",
    "DateTime.Now",
    "DateTime.Today",
    "TimeZoneInfo.Local",
    "TimeProvider.System",

    // ToLocalTime carries the same host dependency as a wall-clock read. It stays out because its only
    // server use is the SQL conversion expression in PostgresDateTimeOffsetConverter.
    "LocalDateTime",
  ];

  /// <summary>
  /// Pins that each allow-list entry still matches the file it names once the path is made relative the
  /// way the scan does it. An entry with a hard-coded separator matches on one OS and silently stops
  /// matching on the other, which turns the scan red only in CI.
  /// </summary>
  [Fact]
  public void AllowListEntries_MatchTheFilesTheyName()
  {
    var serverRoot = Path.Combine(FindRepositoryRoot(), "ControlR.Web.Server");
    var relativePaths = EnumerateServerSourceFiles(serverRoot)
      .Select(file => Path.GetRelativePath(serverRoot, file))
      .ToArray();

    foreach (var allowed in _allowList)
    {
      Assert.True(
        relativePaths.Any(relative => relative.EndsWith(allowed, StringComparison.OrdinalIgnoreCase)),
        $"The allow-list entry '{allowed}' matches no file under ControlR.Web.Server. " +
        "Build it with Path.Combine so it matches on every OS.");
    }
  }

  [Fact]
  public void ServerSource_DoesNotReadTheHostClockOrZoneDirectly()
  {
    var serverRoot = Path.Combine(FindRepositoryRoot(), "ControlR.Web.Server");
    var offenders = new List<string>();

    foreach (var file in EnumerateServerSourceFiles(serverRoot))
    {
      var relative = Path.GetRelativePath(serverRoot, file);

      if (IsExcluded(relative) || _allowList.Any(allowed => relative.EndsWith(allowed, StringComparison.OrdinalIgnoreCase)))
      {
        continue;
      }

      var text = File.ReadAllText(file);
      if (_bannedPatterns.Any(pattern => text.Contains(pattern, StringComparison.Ordinal)))
      {
        offenders.Add(relative);
      }
    }

    Assert.True(
      offenders.Count == 0,
      "These files read the host clock or host zone instead of the injected TimeProvider. Take TimeProvider " +
      "as a constructor or [FromServices] parameter and call GetUtcNow(), which is what lets a test advance " +
      $"the clock. If a file genuinely has no provider to reach, add it to {nameof(TimeSourceGuardrailTests)}.{nameof(_allowList)} " +
      $"with a reason: {string.Join(" | ", offenders)}");
  }

  /// <summary>
  /// Razor files are included because a component can inject the provider as easily as a service can.
  /// </summary>
  private static IEnumerable<string> EnumerateServerSourceFiles(string serverRoot)
  {
    return Directory
      .EnumerateFiles(serverRoot, "*.cs", SearchOption.AllDirectories)
      .Concat(Directory.EnumerateFiles(serverRoot, "*.razor", SearchOption.AllDirectories));
  }

  private static string FindRepositoryRoot()
  {
    var current = new DirectoryInfo(AppContext.BaseDirectory);

    while (current is not null)
    {
      if (File.Exists(Path.Combine(current.FullName, "ControlR.slnx")))
      {
        return current.FullName;
      }

      current = current.Parent;
    }

    throw new DirectoryNotFoundException("Could not locate repository root containing ControlR.slnx.");
  }

  private static bool IsExcluded(string relativePath)
  {
    return relativePath.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
      relativePath.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
      relativePath.StartsWith("Data" + Path.DirectorySeparatorChar + "Migrations", StringComparison.OrdinalIgnoreCase);
  }
}
