using System.Collections.Immutable;
using System.Reflection.PortableExecutable;
using Microsoft.AspNetCore.Http;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ControlR.Libraries.Analyzers.Tests;

/// <summary>
/// Compiles a source snippet against the running .NET and ASP.NET Core frameworks and returns what
/// an analyzer reports for it.
/// </summary>
internal static class AnalyzerHarness
{
  private static readonly Lazy<ImmutableArray<MetadataReference>> _references = new(LoadFrameworkReferences);

  internal static CSharpCompilation CreateCompilation(string source, DiagnosticAnalyzer analyzer)
  {
    // Both diagnostics are disabled by default, so a compilation with no configuration reports nothing.
    var enabled = analyzer.SupportedDiagnostics.ToImmutableDictionary(diagnostic => diagnostic.Id, _ => ReportDiagnostic.Warn);
    var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
      .WithSpecificDiagnosticOptions(enabled);
    return CSharpCompilation.Create("Probe", [CSharpSyntaxTree.ParseText(source)], _references.Value, options);
  }

  internal static int[] FlaggedLines(ImmutableArray<Diagnostic> diagnostics)
  {
    return [.. diagnostics
      .Select(diagnostic => diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1)
      .Order()];
  }

  internal static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(DiagnosticAnalyzer analyzer, string source)
  {
    var compilation = CreateCompilation(source, analyzer);
    return await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
  }

  private static bool IsManaged(string path)
  {
    using var stream = File.OpenRead(path);
    using var reader = new PEReader(stream);
    return reader.HasMetadata;
  }

  private static ImmutableArray<MetadataReference> LoadFrameworkReferences()
  {
    var frameworkDirectories = new[]
    {
      Path.GetDirectoryName(typeof(object).Assembly.Location)!,
      Path.GetDirectoryName(typeof(HttpRequest).Assembly.Location)!,
    };

    // The shared framework folders also hold native images, which carry no metadata to compile against.
    return [.. frameworkDirectories
      .SelectMany(directory => Directory.GetFiles(directory, "*.dll"))
      .Where(IsManaged)
      .Select(path => MetadataReference.CreateFromFile(path))];
  }
}
