using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ControlR.Libraries.Analyzers;

/// <summary>
/// Flags a read of the host clock or host time zone. The server takes its clock from the injected
/// TimeProvider, so a direct read is a stamp no test can move.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WallClockAnalyzer : DiagnosticAnalyzer
{
  private const string Category = "ControlR.Conventions";

  private static readonly DiagnosticDescriptor _rule = new(
    "CR0001",
    "Read the clock through TimeProvider",
    "Take TimeProvider and call GetUtcNow() rather than reading '{0}', which no test can move",
    Category,
    DiagnosticSeverity.Warning,
    isEnabledByDefault: false);

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_rule];

  public override void Initialize(AnalysisContext context)
  {
    context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
    context.EnableConcurrentExecution();
    context.RegisterSyntaxNodeAction(AnalyzeMemberAccess, SyntaxKind.SimpleMemberAccessExpression);
  }

  private static void AnalyzeMemberAccess(SyntaxNodeAnalysisContext context)
  {
    var memberAccess = (MemberAccessExpressionSyntax)context.Node;
    var name = memberAccess.Name.Identifier.ValueText;

    if (context.SemanticModel.GetSymbolInfo(memberAccess).Symbol is not IPropertySymbol property ||
      !IsWallClock(property.ContainingType.ToDisplayString(), name))
    {
      return;
    }

    context.ReportDiagnostic(Diagnostic.Create(_rule, memberAccess.GetLocation(), $"{property.ContainingType.ToDisplayString()}.{name}"));
  }

  private static bool IsWallClock(string containingType, string name)
  {
    return (containingType, name) switch
    {
      ("System.DateTime", "Now") or ("System.DateTime", "UtcNow") or ("System.DateTime", "Today") => true,
      ("System.DateTimeOffset", "Now") or ("System.DateTimeOffset", "UtcNow") or ("System.DateTimeOffset", "LocalDateTime") => true,
      ("System.TimeZoneInfo", "Local") => true,
      ("System.TimeProvider", "System") => true,
      _ => false,
    };
  }
}
