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
  public const string DROPPED = "BHL002";
  public const string FOREIGN_AWAIT = "BHL003";

  public static readonly DiagnosticDescriptor OutsideCoro = new DiagnosticDescriptor(
    ID,
    "Coro.Defer outside a coro",
    "'Coro.Defer' registers on the coro that is running, so calling it from '{0}' attaches " +
      "the cleanup to whatever coro is up the stack. Use 'using var d = Defers.New()' here",
    "Usage",
    DiagnosticSeverity.Error,
    isEnabledByDefault: true);

  //NOTE: a coro that is called and not awaited runs to its first yield and is then dropped
  //      on the floor - half of its body ran, its defers never will, and nothing says so.
  //      BHL refuses the same shape outright: 'coro function must be called via yield'
  public static readonly DiagnosticDescriptor Dropped = new DiagnosticDescriptor(
    DROPPED,
    "A coro call is not awaited",
    "'{0}' is a coro - calling it without 'await' runs it to its first yield and then " +
      "abandons it, and its defers never run. Await it, pass it to Paral, or assign it",
    "Usage",
    DiagnosticSeverity.Error,
    isEnabledByDefault: true);

  //NOTE: a coro's awaiter stores no continuation - inside a coro the parent drives the child
  //      and resumes it directly. An ordinary async method parks on it and is never woken,
  //      with no error at compile time and nothing at runtime either. It just stops
  public static readonly DiagnosticDescriptor ForeignAwait = new DiagnosticDescriptor(
    FOREIGN_AWAIT,
    "A coro awaited outside a coro",
    "awaiting '{0}' from '{1}' parks forever - a coro's awaiter is only woken by the coro " +
      "driving it. Use 'await coros.Await(..)' here",
    "Usage",
    DiagnosticSeverity.Error,
    isEnabledByDefault: true);

  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
  {
    get { return ImmutableArray.Create(OutsideCoro, Dropped, ForeignAwait); }
  }

  public override void Initialize(AnalysisContext ctx)
  {
    ctx.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
    ctx.EnableConcurrentExecution();
    ctx.RegisterSyntaxNodeAction(Check, SyntaxKind.InvocationExpression);
    ctx.RegisterSyntaxNodeAction(CheckDropped, SyntaxKind.InvocationExpression);
    ctx.RegisterSyntaxNodeAction(CheckForeignAwait, SyntaxKind.AwaitExpression);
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

  static void CheckDropped(SyntaxNodeAnalysisContext ctx)
  {
    var call = (InvocationExpressionSyntax)ctx.Node;

    //NOTE: only a call whose value nobody takes. An argument, an assignment and an explicit
    //      discard are all somebody taking it
    if(!(call.Parent is ExpressionStatementSyntax))
      return;

    var target = ctx.SemanticModel.GetSymbolInfo(call).Symbol as IMethodSymbol;
    if(target == null || !IsCoro(target.ReturnType))
      return;

    ctx.ReportDiagnostic(Diagnostic.Create(Dropped, call.GetLocation(), target.Name));
  }

  static void CheckForeignAwait(SyntaxNodeAnalysisContext ctx)
  {
    var await_at = (AwaitExpressionSyntax)ctx.Node;

    var t = ctx.SemanticModel.GetTypeInfo(await_at.Expression).Type;
    if(!IsNode(t))
      return;

    var owner = Owner(ctx, await_at);
    if(owner != null && owner.IsAsync &&
       owner.ReturnType?.ToDisplayString() == "bhl.spike.csharp.Coro")
      return;

    ctx.ReportDiagnostic(Diagnostic.Create(ForeignAwait, await_at.GetLocation(),
      t.Name, owner == null ? "here" : owner.Name));
  }

  //NOTE: Coro and Paral both, and whatever else is driven by a parent ticking it
  static bool IsNode(ITypeSymbol t)
  {
    for(var b = t; b != null; b = b.BaseType)
      if(b.Name == "Node" && b.ContainingNamespace?.ToDisplayString() == "bhl.spike.csharp")
        return true;
    return false;
  }

  //NOTE: by name rather than by the full string, so Coro<T> is covered the day it exists
  static bool IsCoro(ITypeSymbol t)
  {
    return t != null && t.Name == "Coro" &&
      t.ContainingNamespace?.ToDisplayString() == "bhl.spike.csharp";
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
