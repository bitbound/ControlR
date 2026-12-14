using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ControlR.Libraries.Analyzers;

/// <summary>
/// Flags an absolute URL origin read from the request. The request's scheme and host are
/// caller-controlled, so a URL built from them can aim a token-bearing link at an attacker's host.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RequestOriginAnalyzer : DiagnosticAnalyzer
{
  private const string Category = "ControlR.Conventions";
  private const string HeaderDictionary = "Microsoft.AspNetCore.Http.IHeaderDictionary";
  private const string LinkGenerator = "Microsoft.AspNetCore.Routing.LinkGenerator";

  // Keyed by the type the method is called on, so an extension method matches its receiver.
  private static readonly (string Type, string Name)[] _bannedMethods =
  [
    ("Microsoft.AspNetCore.Components.NavigationManager", "ToAbsoluteUri"),
    ("Microsoft.AspNetCore.Http.HttpRequest", "GetDisplayUrl"),
  ];

  private static readonly Dictionary<string, string[]> _bannedProperties = new(StringComparer.Ordinal)
  {
    ["Microsoft.AspNetCore.Http.HttpRequest"] = ["Scheme", "Host"],
    ["Microsoft.AspNetCore.Components.NavigationManager"] = ["BaseUri"],
  };

  private static readonly string[] _hostHeaders = ["Host", "X-Forwarded-Host"];

  private static readonly DiagnosticDescriptor _rule = new(
    "CR0002",
    "Do not derive a URL origin from the request",
    "Build outbound URLs with IPublicUrlProvider, because the origin read through '{0}' is caller-controlled",
    Category,
    DiagnosticSeverity.Warning,
    isEnabledByDefault: false);

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [_rule];

  public override void Initialize(AnalysisContext context)
  {
    context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
    context.EnableConcurrentExecution();
    context.RegisterSyntaxNodeAction(AnalyzeElementAccess, SyntaxKind.ElementAccessExpression);
    context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    context.RegisterSyntaxNodeAction(AnalyzeMemberAccess, SyntaxKind.SimpleMemberAccessExpression);
  }

  private static void AnalyzeElementAccess(SyntaxNodeAnalysisContext context)
  {
    var elementAccess = (ElementAccessExpressionSyntax)context.Node;
    var expression = elementAccess.ArgumentList.Arguments.FirstOrDefault()?.Expression;

    if (context.SemanticModel.GetSymbolInfo(elementAccess).Symbol is not IPropertySymbol indexer ||
      indexer.ContainingType.ToDisplayString() != HeaderDictionary ||
      expression is null ||
      context.SemanticModel.GetConstantValue(expression) is not { HasValue: true, Value: string header } ||
      !_hostHeaders.Contains(header, StringComparer.OrdinalIgnoreCase))
    {
      return;
    }

    context.ReportDiagnostic(Diagnostic.Create(_rule, elementAccess.GetLocation(), $"Headers[\"{header}\"]"));
  }

  private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
  {
    var invocation = (InvocationExpressionSyntax)context.Node;
    var receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
    var receiverType = receiver is null ? null : context.SemanticModel.GetTypeInfo(receiver).Type?.ToDisplayString();
    var symbolInfo = context.SemanticModel.GetSymbolInfo(invocation);

    // A null literal argument leaves some overloads ambiguous, so the candidates stand in for the symbol.
    ImmutableArray<ISymbol> candidates = symbolInfo.Symbol is { } symbol ? [symbol] : symbolInfo.CandidateSymbols;
    var banned = candidates.OfType<IMethodSymbol>().FirstOrDefault(method => IsBannedMethod(method, receiverType));

    if (banned is null)
    {
      return;
    }

    context.ReportDiagnostic(Diagnostic.Create(_rule, invocation.GetLocation(), $"{receiverType ?? banned.ContainingType.ToDisplayString()}.{banned.Name}"));
  }

  private static void AnalyzeMemberAccess(SyntaxNodeAnalysisContext context)
  {
    var memberAccess = (MemberAccessExpressionSyntax)context.Node;

    if (context.SemanticModel.GetSymbolInfo(memberAccess).Symbol is not IPropertySymbol property ||
      !_bannedProperties.TryGetValue(property.ContainingType.ToDisplayString(), out var names) ||
      !names.Contains(property.Name, StringComparer.Ordinal))
    {
      return;
    }

    context.ReportDiagnostic(Diagnostic.Create(_rule, memberAccess.GetLocation(), $"{property.ContainingType.ToDisplayString()}.{property.Name}"));
  }

  private static bool IsBannedMethod(IMethodSymbol method, string? receiverType)
  {
    var declaringType = method.ContainingType.ToDisplayString();
    var isLinkGenerator = LinkGenerator == declaringType || LinkGenerator == receiverType;
    return isLinkGenerator
      ? method.Name.StartsWith("GetUri", StringComparison.Ordinal)
      : _bannedMethods.Any(banned =>
        (banned.Type == declaringType || banned.Type == receiverType) && banned.Name == method.Name);
  }
}
