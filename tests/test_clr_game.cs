using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using bhl;
using bhl.spike.clr;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Xunit.Abstractions;

// Emits the whole of a real Unity game's BHL and compiles the result with Roslyn - the only
// measurement that says whether the backend survives code nobody wrote for it. Needs the game
// checked out and its Unity assemblies built, and does nothing otherwise, so it is a no-op for
// everyone else. Point BHL_GAME_DIR elsewhere to run it against another one.
public class TestCLRGame : BHL_TestBase
{
  readonly ITestOutputHelper _o;
  public TestCLRGame(ITestOutputHelper o) { _o = o; }

  [Fact]
  public void TestEmitsAndCompiles()
  {
    string game = Environment.GetEnvironmentVariable("BHL_GAME_DIR") ??
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "dev/drm");
    string proj_file = Path.Combine(game, "configs/bhl.proj");
    string asm_dir = Path.Combine(game, "unity/Library/ScriptAssemblies");
    string unity = "/Applications/Unity/Hub/Editor/2022.3.62f2/Unity.app/Contents/Managed/UnityEngine";
    if(!File.Exists(proj_file) || !Directory.Exists(asm_dir))
      return;

    var dlls = Directory.GetFiles(asm_dir, "*.dll")
      .Where(f => !Path.GetFileName(f).StartsWith("bhl")).ToList();
    if(Directory.Exists(unity))
      dlls.AddRange(Directory.GetFiles(unity, "*.dll"));
    var game_refs = dlls.Select(f => MetadataReference.CreateFromFile(f))
      .Cast<MetadataReference>().ToList();
    var probe = CSharpCompilation.Create("probe", Array.Empty<SyntaxTree>(), game_refs);

    var by_name = new Dictionary<string, INamedTypeSymbol>();
    //NOTE: a binding may point at a static helper taking the instance first, which is what
    //      the manifest calls a self_arg - here it's inferred, a generator would know
    var statics = new Dictionary<string, List<IMethodSymbol>>();
    void WalkNs(INamespaceSymbol ns)
    {
      foreach(var t in ns.GetTypeMembers())
      {
        if(t.DeclaredAccessibility != Accessibility.Public)
          continue;
        if(t.Arity == 0 && !by_name.ContainsKey(t.Name))
          by_name[t.Name] = t;
        foreach(var m in t.GetMembers().OfType<IMethodSymbol>())
        {
          if(!m.IsStatic || m.DeclaredAccessibility != Accessibility.Public ||
             m.Parameters.Length == 0 || m.MethodKind != MethodKind.Ordinary)
            continue;
          if(!statics.TryGetValue(m.Name, out var l))
            statics[m.Name] = l = new List<IMethodSymbol>();
          l.Add(m);
        }
      }
      foreach(var c in ns.GetNamespaceMembers())
        WalkNs(c);
    }
    WalkNs(probe.GlobalNamespace);

    //NOTE: '[BhlClass(typeof(UIWindowBase))] interface UIWindow' - the only place that says
    //      which C# type a BHL name is. Matching by simple name picks a namesake instead
    var declared = new Dictionary<string, INamedTypeSymbol>();
    string decls_dir = Path.Combine(game, "unity/Assets/Code/bhl/Bind/Decls");
    if(Directory.Exists(decls_dir))
    {
      var trees = Directory.GetFiles(decls_dir, "*.cs")
        .Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f)).ToList();
      var dcomp = CSharpCompilation.Create("decls", trees, game_refs);
      foreach(var dtree in trees)
      {
        var model = dcomp.GetSemanticModel(dtree);
        foreach(var td in dtree.GetRoot().DescendantNodes()
          .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>())
        {
          foreach(var attr in td.AttributeLists.SelectMany(l => l.Attributes))
          {
            string an = attr.Name.ToString();
            if(an != "BhlClass" && an != "BhlInterface")
              continue;
            var args = attr.ArgumentList?.Arguments;
            if(args == null)
              continue;
            var tof = args.Value.Select(a => a.Expression)
              .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()
              .FirstOrDefault();
            if(tof == null)
              continue;
            var cst = model.GetTypeInfo(tof.Type).Type as INamedTypeSymbol;
            if(cst == null)
              continue;
            //NOTE: an explicit name comes first, '[BhlClass("Name", typeof(T))]'
            var lit = args.Value.FirstOrDefault()?.Expression
              as Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax;
            declared[lit?.Token.ValueText ?? td.Identifier.Text] = cst;
          }
        }
      }
    }
    _o.WriteLine($"declared types: {declared.Count}");

    var proj = ProjectConf.ReadFromFile(proj_file);
    var files = new List<string>();
    proj.CollectSourceFiles(files);
    files = BuildUtils.NormalizeFilePaths(files);

    var ts = new Types();
    proj.LoadBindings()?.Register(ts);

    var hub = CompileErrorsHub.MakeEmpty();
    var procs = new Dictionary<string, ANTLR_Processor>();
    foreach(var f in files)
    {
      FileImports imps;
      using(var s = File.OpenRead(f))
        imps = CompilationExecutor.ParseWorker.ParseMaybeImports(proj.inc_path, f, s);
      var mdl = new bhl.ModuleDeclared(proj.inc_path.FilePath2ModuleName(f, true), f);
      using(var s = File.OpenRead(f))
        procs[f] = ANTLR_Processor.ParseAndMakeProcessor(mdl, imps, s, ts, hub, null, out _);
    }
    var bundle = new ProjectCompilationStateBundle(ts);
    bundle.file2proc = procs;
    bundle.file2cached = null;
    ANTLR_Processor.ProcessAll(bundle);

    var manifest = new NativeManifest();
    int plain = 0, self_arg = 0, unknown = 0;
    void Walk(Namespace ns)
    {
      foreach(var sym in ns)
      {
        if(sym is Namespace child) { Walk(child); continue; }
        if(!(sym is ClassSymbolNative || sym is EnumSymbolNative || sym is InterfaceSymbolNative))
          continue;
        if(((INativeType)sym).GetNativeType() != null)
          continue;

        string path = ScopeExtensions.GetFullTypePath((Symbol)sym).ToString();
        INamedTypeSymbol cs;
        if(!declared.TryGetValue(sym.name, out cs))
          by_name.TryGetValue(sym.name, out cs);
        manifest.Add(path, NativeManifest.Kind.Type,
          cs != null ? cs.ToDisplayString() : "Missing." + sym.name, null);

        if(cs == null)
          continue;

        foreach(var m in (IEnumerable<Symbol>)sym)
        {
          if(!(m is FuncSymbolNative || m is FieldSymbol))
            continue;

          int args = (m as FuncSymbol)?.GetTotalArgsNum() ?? 0;
          if(HasMember(cs, m.name, args))
          {
            manifest.Add(path + "." + m.name, NativeManifest.Kind.Member, null, m.name,
              CastsOfMember(cs, m.name, args));
            ++plain;
            continue;
          }

          IMethodSymbol helper = null;
          int want = args + 1;
          if(statics.TryGetValue(m.name, out var cands))
            helper = cands.FirstOrDefault(h => h.Parameters.Length == want &&
              probe.ClassifyConversion(cs, h.Parameters[0].Type).IsImplicit);

          if(helper != null)
          {
            manifest.Add(path + "." + m.name, NativeManifest.Kind.SelfArg,
              helper.ContainingType.ToDisplayString(), helper.Name,
              CastsOf(helper.Parameters.Skip(1)));
            ++self_arg;
          }
          else
          {
            manifest.Add(path + "." + m.name, NativeManifest.Kind.Member, null, m.name);
            ++unknown;
          }
        }
      }
    }
    Walk(ts.ns);
    _o.WriteLine($"members: {plain} plain, {self_arg} self-arg, {unknown} unresolved");

    var ok = new List<(AST_Module, Namespace)>();
    foreach(var ff in files)
    {
      var rr = procs[ff].result;
      if(rr.errors.Count == 0) ok.Add((rr.ast, rr.module.ns));
    }

    //NOTE: the guard is that every module emits at all - the error count below is a measure,
    //      not a threshold, since it depends on the game checked out
    var src = CsEmitter.Emit(ok, "Gen", manifest);
    Assert.NotEmpty(src);
    _o.WriteLine($"modules: {ok.Count}/{files.Count}");
    var tree = CSharpSyntaxTree.ParseText(src);
    var refs = new List<MetadataReference>(game_refs);
    refs.AddRange(AppDomain.CurrentDomain.GetAssemblies()
      .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
      .Where(a => a.GetName().Name != "bhl")
      .Select(a => MetadataReference.CreateFromFile(a.Location)));
    var comp = CSharpCompilation.Create("all", new[] { tree }, refs,
      new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    var all = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    var errs = all.Where(d => !d.GetMessage().Contains("Missing")).ToList();
    _o.WriteLine($"lines: {src.Split('\n').Length}, errors: {errs.Count} (+{all.Count - errs.Count} from unresolved types)");
    foreach(var g in errs.GroupBy(d => d.Id).OrderByDescending(g => g.Count()).Take(8))
      _o.WriteLine($"  {g.Count(),5}  {g.Key}: {g.First().GetMessage()}");

    var dump = Environment.GetEnvironmentVariable("BHL_GAME_DUMP");
    if(dump != null)
    {
      var lines = src.Split('\n');
      foreach(var d in errs.Where(d => d.Id == dump).Take(30))
        _o.WriteLine($"  @{d.Location.GetLineSpan().StartLinePosition.Line+1}: " +
          lines[d.Location.GetLineSpan().StartLinePosition.Line].Trim());
    }
  }

  static string CastOf(ITypeSymbol t)
  {
    switch(t.SpecialType)
    {
      case SpecialType.System_Single: return "float";
      case SpecialType.System_Int32: return "int";
      case SpecialType.System_UInt32: return "uint";
      case SpecialType.System_Int16: return "short";
      case SpecialType.System_UInt16: return "ushort";
      case SpecialType.System_Byte: return "byte";
      case SpecialType.System_SByte: return "sbyte";
      case SpecialType.System_UInt64: return "ulong";
      case SpecialType.System_Decimal: return "decimal";
      default: return null;
    }
  }

  static string[] CastsOf(IEnumerable<IParameterSymbol> ps)
  {
    var l = ps.Select(p => CastOf(p.Type)).ToArray();
    return l.Any(c => c != null) ? l : null;
  }

  //NOTE: the BHL symbol's own arity is the only way to tell which overload was bound - a
  //      SetLocalPosition(Vector3) bound as one arg is not the SetLocalPosition(x, y, z)
  static string[] CastsOfMember(INamedTypeSymbol cs, string name, int args)
  {
    ISymbol found = null;
    for(var t = cs; t != null; t = t.BaseType)
    {
      foreach(var m in t.GetMembers(name))
      {
        if(m.DeclaredAccessibility != Accessibility.Public) continue;
        if(found != null) return null;
        found = m;
      }
      if(found != null) break;
    }
    if(found is IFieldSymbol f)
      return CastOf(f.Type) == null ? null : new[] { CastOf(f.Type) };
    if(found is IPropertySymbol pr)
      return CastOf(pr.Type) == null ? null : new[] { CastOf(pr.Type) };
    if(found is IMethodSymbol me)
      return me.Parameters.Length == args ? CastsOf(me.Parameters) : null;
    return null;
  }

  //NOTE: the name alone isn't the member - an overload of a different arity is a different
  //      binding, and taking it hides the self-arg helper the declaration really meant
  static bool Fits(ISymbol s, int args)
  {
    if(s is IMethodSymbol m)
      return m.Parameters.Length == args;
    return args == 0 && (s is IFieldSymbol || s is IPropertySymbol);
  }

  static bool HasMember(INamedTypeSymbol t, string name, int args)
  {
    for(var b = t; b != null; b = b.BaseType)
      if(b.GetMembers(name).Any(s => Fits(s, args)))
        return true;
    foreach(var i in t.AllInterfaces)
      if(i.GetMembers(name).Any(s => Fits(s, args)))
        return true;
    return false;
  }
}
