using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace bhl.spike.csharp
{

// The one thing a generator can't do and the language doesn't: say that Coro.Defer belongs
// inside a coro. From a plain func it still compiles - the coro marker is set, because some
// coro up the stack is mid-step - and the cleanup silently attaches to that one, running when
// *it* ends rather than when the func returns.
//
// The other direction needs no help: Defers is a ref struct, so using it in a coro is CS4012.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class DeferAnalyzer : DiagnosticAnalyzer
{
  public const string ID = "BHL001";

  public static readonly DiagnosticDescriptor OutsideCoro = new DiagnosticDescriptor(
    ID,
    "Coro.Defer outside a coro",
    "'Coro.Defer' registers on the coro that is running, so calling it from '{0}' attaches " +
      "the cleanup to whatever coro is up the stack. Use 'using var d = Defers.New()' here",
    "Usage",
    DiagnosticSeverity.Error,
    isEnabledByDefault: true);

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
  {
    get { return ImmutableArray.Create(OutsideCoro); }
  }

  public override void Initialize(AnalysisContext ctx)
  {
    ctx.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
    ctx.EnableConcurrentExecution();
    ctx.RegisterSyntaxNodeAction(Check, SyntaxKind.InvocationExpression);
  }

  static void Check(SyntaxNodeAnalysisContext ctx)
  {
    var call = (InvocationExpressionSyntax)ctx.Node;

    var target = ctx.SemanticModel.GetSymbolInfo(call).Symbol as IMethodSymbol;
    if(target == null || target.Name != "Defer" ||
       target.ContainingType?.ToDisplayString() != "bhl.spike.csharp.Coro")
      return;

    //NOTE: the nearest body, which may be a lambda rather than the method holding it
    var owner = Owner(ctx, call);
    if(owner != null && owner.IsAsync &&
       owner.ReturnType?.ToDisplayString() == "bhl.spike.csharp.Coro")
      return;

    ctx.ReportDiagnostic(Diagnostic.Create(OutsideCoro, call.GetLocation(),
      owner == null ? "here" : owner.Name));
  }

  static IMethodSymbol Owner(SyntaxNodeAnalysisContext ctx, SyntaxNode at)
  {
    foreach(var up in at.Ancestors())
    {
      if(up is LambdaExpressionSyntax || up is AnonymousMethodExpressionSyntax)
        return ctx.SemanticModel.GetSymbolInfo(up).Symbol as IMethodSymbol;
      if(up is LocalFunctionStatementSyntax || up is MethodDeclarationSyntax ||
         up is AccessorDeclarationSyntax || up is ConstructorDeclarationSyntax)
        return ctx.SemanticModel.GetDeclaredSymbol(up) as IMethodSymbol;
    }
    return null;
  }
}

}
