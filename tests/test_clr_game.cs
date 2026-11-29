using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using bhl;
using bhl.spike.clr;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Syn = Microsoft.CodeAnalysis.CSharp.Syntax;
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
    //NOTE: the same set the generated code is compiled against - with a different one a type
    //      can resolve to a different assembly and read as a class where it is a struct
    game_refs.AddRange(AppDomain.CurrentDomain.GetAssemblies()
      .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
      .Where(a => a.GetName().Name != "bhl")
      .Select(a => MetadataReference.CreateFromFile(a.Location)));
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
        //NOTE: a game type and a BCL namesake both answer to 'Vector3' - a binding means the
        //      game's, so System loses whichever order they are walked in
        if(t.Arity == 0 && (!by_name.TryGetValue(t.Name, out var had) ||
           (Bcl(had) && !Bcl(t))))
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
    _o.WriteLine($"public types reachable in the reference set: {by_name.Count}");

    var proj = ProjectConf.ReadFromFile(proj_file);
    //NOTE: every .cs the front end reads as a binding, the included projects' ones too - the
    //      M3 library brings its own and its shims say the same things
    var bind_srcs = new List<string>();
    foreach(var b in proj.bindings)
      foreach(var pat in b.sources)
        bind_srcs.AddRange(BuildUtils.Glob(pat).Where(f => f.EndsWith(".cs") && File.Exists(f)));

    //NOTE: '[BhlClass(typeof(UIWindowBase))] interface UIWindow' - the only place that says
    //      which C# type a BHL name is. Matching by simple name picks a namesake instead
    var declared = new Dictionary<string, INamedTypeSymbol>();
    //NOTE: a Bind folder sits next to the generated bindings of whichever project wrote them,
    //      so they are found through those rather than named outright
    //NOTE: a declaration is wherever someone wrote one - they are not gathered in a folder,
    //      so the file saying '[Bhl..]' at all is the only way to find them
    var decl_files = new List<string>();
    foreach(var root in new[] { Path.Combine(game, "unity/Assets"),
      Path.Combine(game, "composer/vendor") })
    {
      if(!Directory.Exists(root))
        continue;
      foreach(var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
      {
        //NOTE: what the generator wrote, which is the thing being replaced here
        //NOTE: '/dotnet/' is another host's bindings - the ATF runner binds its own names,
        //      which the game declares in BHL instead
        if(f.Contains(Path.DirectorySeparatorChar + "Auto") || f.Contains("autobind") ||
           f.Contains("/Library/") || f.Contains("/Temp/") || f.Contains("/obj/") ||
           f.Contains("/dotnet/") || f.Contains("/template/"))
          continue;
        var text = File.ReadAllText(f);
        if(text.Contains("[BhlBind") || text.Contains("[BhlClass") ||
           text.Contains("[BhlInterface") || text.Contains("[BhlCoroutine"))
          decl_files.Add(f);
      }
    }
    decl_files = decl_files.Distinct().ToList();
    _o.WriteLine($"declaration files: {decl_files.Count}");
    //NOTE: what each BHL symbol is in C#, straight from the declaration the generator reads
    var bound = new Dictionary<string, NativeManifest.Entry>();
    {
      var trees = decl_files
        .Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f)).ToList();
      var dcomp = CSharpCompilation.Create("decls", trees, game_refs);
      foreach(var dtree in trees)
      {
        var model = dcomp.GetSemanticModel(dtree);
        foreach(var td in dtree.GetRoot().DescendantNodes()
          .OfType<Syn.TypeDeclarationSyntax>())
        {
          var cls = AttrOf(td, "BhlClass") ?? AttrOf(td, "BhlInterface");
          var tof = cls?.ArgumentList?.Arguments.Select(a => a.Expression)
            .OfType<Syn.TypeOfExpressionSyntax>().FirstOrDefault();
          var cst = tof == null ? null : model.GetTypeInfo(tof.Type).Type as INamedTypeSymbol;
          if(cst == null)
            continue;

          //NOTE: an explicit name comes first, '[BhlClass("Name", typeof(T))]'
          string bhl_name = StrArgOf(cls) ?? td.Identifier.Text;
          declared[bhl_name] = cst;

          var dsym = model.GetDeclaredSymbol(td);
          foreach(var mem in td.Members)
            ReadDeclMember(bhl_name, cst, dsym, mem, bound);
        }

        //NOTE: a global func is the C# method itself, marked where it stands rather than
        //      declared in an interface
        foreach(var md in dtree.GetRoot().DescendantNodes().OfType<Syn.MethodDeclarationSyntax>())
        {
          var b = AttrOf(md, "BhlBind");
          if(b == null || !md.Modifiers.Any(k => k.ValueText == "static"))
            continue;
          var owner = md.Ancestors().OfType<Syn.TypeDeclarationSyntax>().FirstOrDefault();
          var osym = owner == null ? null : model.GetDeclaredSymbol(owner);
          if(osym == null)
            continue;
          bound[StrArgOf(b) ?? md.Identifier.Text] = new NativeManifest.Entry() {
            kind = NativeManifest.Kind.Func, type = osym.ToDisplayString(),
            member = md.Identifier.Text, defaults = DefaultsOf(md.ParameterList) };
        }
      }
    }
    _o.WriteLine($"declared types: {declared.Count}, declared symbols: {bound.Count}");

    var files = new List<string>();
    proj.CollectSourceFiles(files);
    files = BuildUtils.NormalizeFilePaths(files);

    //NOTE: the symbol table the front end runs on, built from the declarations alone - no
    //      bindings DLL, no generated registration
    var sw_build = System.Diagnostics.Stopwatch.StartNew();
    var ts = DeclBindings.Build(decl_files, game_refs, out var db,
      Environment.GetEnvironmentVariable("BHL_GAME_CONF_NS") ?? "BitGames.Autogen");
    _o.WriteLine($"decl-built Types: {sw_build.ElapsedMilliseconds} ms, " +
      $"{db.unresolved.Count} C# types unresolved," +
      $" {db.warnings.Count} warnings");
    foreach(var w in db.warnings)
      _o.WriteLine($"  warning {w}");

    //NOTE: the registered one is still built, but only as the thing to measure against -
    //      nothing downstream uses it. With no DLL to load there is simply nothing to compare
    var dll_ts = new Types();
    proj.LoadBindings()?.Register(dll_ts);
    {
      int want = 0, got = 0, same_sig = 0;
      var missing = new List<string>();
      void Cmp(Namespace a, Namespace b)
      {
        foreach(var sym in a)
        {
          if(sym is Namespace c) { Cmp(c, b); continue; }
          if(!(sym is FuncSymbolNative || sym is ClassSymbolNative ||
               sym is EnumSymbolNative || sym is InterfaceSymbolNative))
            continue;
          ++want;
          var mine = b.Resolve(sym.name);
          if(mine == null)
          {
            missing.Add(sym.GetType().Name + " " + sym.name);
            continue;
          }
          ++got;
          if(sym is FuncSymbolNative fa && mine is FuncSymbolNative fb)
          {
            string Sig(FuncSymbolNative f)
            {
              var ps = new List<string>();
              for(int i = 0; i < f.GetTotalArgsNum(); ++i)
                ps.Add(f.TryGetArg(i)?.type.Get()?.GetName() ?? "?");
              return f.GetReturnType()?.GetName() + "(" + string.Join(",", ps) + ")";
            }
            if(Sig(fa) == Sig(fb))
              ++same_sig;
            else
              _o.WriteLine($"  SHAPE {sym.name}: want {Sig(fa)} got {Sig(fb)}");
          }
          else if(!(sym is FuncSymbolNative))
          {
            ++same_sig;
            //NOTE: a type with no members is a type in name only
            int na = sym is IScope sa ? ((IEnumerable<Symbol>)sa).Count() : 0;
            int nb = mine is IScope sb ? ((IEnumerable<Symbol>)sb).Count() : 0;
            if(na > 0 && nb == 0)
              _o.WriteLine($"  EMPTY {sym.name}: want {na} members, got none");
          }
        }
      }
      Cmp(dll_ts.ns, ts.ns);
      if(want > 0)
        _o.WriteLine($"  against the registered one: {got}/{want} symbols," +
          $" {same_sig} with a matching shape");
      foreach(var g in missing.GroupBy(x => x.Split(' ')[0])
        .OrderByDescending(g => g.Count()))
        _o.WriteLine($"  missing {g.Count(),5} {g.Key}: " +
          string.Join(", ", g.Select(x => x.Split(' ')[1]).Take(8)));
    }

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

    //NOTE: the hub is shared, so a module's result carries every module's errors - distinct
    //      ones are the measure, and an error naming no file would be lost by attribution
    var front_errs = files.SelectMany(f => procs[f].result.errors.Select(e => e.text))
      .Distinct().ToList();
    _o.WriteLine($"front end: {front_errs.Count} distinct errors");
    foreach(var e in front_errs.Take(15))
      _o.WriteLine($"    {e}");

    Func<IType, INamedTypeSymbol> CsOf = t =>
    {
      if(!(t is ClassSymbolNative || t is InterfaceSymbolNative) || !(t is Symbol sm))
        return null;
      INamedTypeSymbol r;
      if(declared.TryGetValue(sm.name, out r) || by_name.TryGetValue(sm.name, out r))
        return r;
      return null;
    };

    var manifest = new NativeManifest();
    int plain = 0, self_arg = 0, unknown = 0, read = 0, globals = 0;
    var guessed = new List<string>();
    void Walk(Namespace ns)
    {
      foreach(var sym in ns)
      {
        if(sym is Namespace child) { Walk(child); continue; }

        //NOTE: a global native is a C# method of its own, so the generated code can call it
        //      outright - nothing about it has to go through the stack
        if(sym is FuncSymbolNative gf)
        {
          //NOTE: a coro hands back something that has to be ticked, which a plain call is
          //      not - it keeps going through the stack
          if(gf.attribs.HasFlag(FuncAttrib.Coro))
            continue;
          if(!bound.TryGetValue(gf.name, out var gb))
            continue;
          var gon = probe.GetTypeByMetadataName(gb.type);
          if(gon == null)
            continue;
          var gcasts = CastsOfMember(gon, gb.member, gf.GetTotalArgsNum(), out var grt, gf,
            0, out var gnames);
          manifest.Add(ScopeExtensions.GetFullTypePath(gf).ToString(), gb.kind, gb.type,
            gb.member, gcasts, NeedsConv(gf.GetReturnType(), grt) ? grt.ToDisplayString() : null,
            defaults: gb.defaults?.Select(d => d == null ? null : Qualify(d, by_name)).ToArray(),
            names: gnames);
          ++globals;
          continue;
        }

        if(!(sym is ClassSymbolNative || sym is EnumSymbolNative || sym is InterfaceSymbolNative))
          continue;
        if(((INativeType)sym).GetNativeType() != null)
          continue;

        string path = ScopeExtensions.GetFullTypePath((Symbol)sym).ToString();
        //NOTE: what built the symbol knows which C# type it meant; the rest is a guess by
        //      name, which two assemblies can both answer
        INamedTypeSymbol cs;
        if(!db.types.TryGetValue(sym.name, out cs) && !declared.TryGetValue(sym.name, out cs))
          by_name.TryGetValue(sym.name, out cs);
        manifest.Add(path, NativeManifest.Kind.Type,
          cs != null ? cs.ToDisplayString() : "Missing." + sym.name, null,
          val_type: cs != null && cs.IsValueType);

        if(cs == null)
          continue;

        foreach(var m in (IEnumerable<Symbol>)sym)
        {
          if(!(m is FuncSymbolNative || m is FieldSymbol))
            continue;

          int args = (m as FuncSymbol)?.GetTotalArgsNum() ?? 0;

          //NOTE: a member declared on a base belongs to the base's declaration - BHL
          //      inherits it, and what it is in C# is inherited with it
          NativeManifest.Entry b = null;
          foreach(var anc in Ancestry(sym))
            if(bound.TryGetValue(anc + "." + m.name, out b))
              break;

          if(b != null)
          {
            //NOTE: a shim calls an extension method as if it were the instance's own, which
            //      it is not once the usings are gone - this spells out the static
            if(b.KindOrDefault == NativeManifest.Kind.Member && !HasMember(cs, b.member, args) &&
               statics.TryGetValue(b.member, out var ext))
            {
              var xh = ext.FirstOrDefault(h => HelperFits(probe, CsOf, h, m, cs, args));
              if(xh != null)
                b = new NativeManifest.Entry() { kind = NativeManifest.Kind.SelfArg,
                  type = xh.ContainingType.ToDisplayString(), member = xh.Name };
            }

            //NOTE: the shim says which C# member it is, the signature still has to be read
            var on = b.kind == NativeManifest.Kind.Member ? cs
              : probe.GetTypeByMetadataName(b.type);
            int skip = b.kind == NativeManifest.Kind.SelfArg ? 1 : 0;
            ITypeSymbol brt = null;
            string[] bnames = null;
            var bcasts = on == null ? null
              : CastsOfMember(on, b.member, args + skip, out brt, m, skip, out bnames);
            string bret = NeedsConv(BhlTypeOf(m), brt) ? brt.ToDisplayString() : null;
            //NOTE: a field is written through the same type it is read through
            if(bret != null && m is FieldSymbol)
              bcasts = new[] { bret };
            //NOTE: a default is written the way the binding file could, with its usings -
            //      here the type it names has to be spelled in full
            var defs = b.defaults?.Select(d => d == null ? null : Qualify(d, by_name)).ToArray();
            manifest.Add(path + "." + m.name, b.kind, b.type, b.member, bcasts, bret,
              defaults: defs, names: bnames);
            ++read;
            continue;
          }

          if(HasMember(cs, m.name, args))
          {
            var pcasts = CastsOfMember(cs, m.name, args, out var prt, m, 0, out var pnames);
            string pret = NeedsConv(BhlTypeOf(m), prt) ? prt.ToDisplayString() : null;
            if(pret != null && m is FieldSymbol)
              pcasts = new[] { pret };
            manifest.Add(path + "." + m.name, NativeManifest.Kind.Member, null, m.name,
              pcasts, pret, names: pnames);
            ++plain;
            continue;
          }

          IMethodSymbol helper = null;
          int want = args + 1;
          if(statics.TryGetValue(m.name, out var cands))
            helper = cands.FirstOrDefault(h => HelperFits(probe, CsOf, h, m, cs, args));

          if(helper != null)
          {
            manifest.Add(path + "." + m.name, NativeManifest.Kind.SelfArg,
              helper.ContainingType.ToDisplayString(), helper.Name,
              CastsOf(helper.Parameters.Skip(1), m),
              NeedsConv(BhlTypeOf(m), helper.ReturnType) ? helper.ReturnType.ToDisplayString() : null);
            ++self_arg;
          }
          else
          {
            manifest.Add(path + "." + m.name, NativeManifest.Kind.Member, null, m.name);
            ++unknown;
            guessed.Add(path + "." + m.name + "\t" + (m is FieldSymbol ? "field" : "func") +
              "\t" + cs.ToDisplayString());
          }
        }
      }
    }
    Walk(ts.ns);
    foreach(var g in guessed.GroupBy(x => x.Split('\t')[2])
      .OrderByDescending(g => g.Count()).Take(10))
      _o.WriteLine($"  guessed {g.Count(),4} on {g.Key}: " +
        string.Join(", ", g.Select(x => x.Split('\t')[0].Split('.').Last()).Take(6)));
    _o.WriteLine($"globals: {globals}; members: {read} read, {plain} plain, {self_arg} self-arg, {unknown} guessed");
    _o.WriteLine($"with a result cast: {manifest.entries.Count(e => e.ret != null)}, " +
      $"with arg casts: {manifest.entries.Count(e => e.casts != null)}");
    foreach(var e in manifest.entries.Where(e => e.bhl.EndsWith("MaskType") ||
      e.bhl.EndsWith("SpawnType") || e.bhl.EndsWith(".Type")).Take(5))
      _o.WriteLine($"  ENTRY {e.bhl} kind={e.KindOrDefault} type={e.type} member={e.member} ret={e.ret}");

    var ok = new List<(AST_Module, Namespace)>();
    foreach(var ff in files)
    {
      var rr = procs[ff].result;
      if(rr.errors.Count == 0) ok.Add((rr.ast, rr.module.ns));
    }

    //NOTE: the guard is that every module emits at all - the error count below is a measure,
    //      not a threshold, since it depends on the game checked out
    var sw_emit = System.Diagnostics.Stopwatch.StartNew();
    var src = CsEmitter.Emit(ok, "BhlScript", manifest);
    sw_emit.Stop();
    Assert.NotEmpty(src);
    _o.WriteLine($"modules: {ok.Count}/{files.Count}");
    var sw_parse = System.Diagnostics.Stopwatch.StartNew();
    var tree = CSharpSyntaxTree.ParseText(src);
    sw_parse.Stop();
    //NOTE: the generated code belongs in the game assembly, where the internal helpers it
    //      calls are visible. Compiled outside one, every such call is CS0122 - and Roslyn
    //      stops at inaccessibility, so a wrong argument count behind it never gets reported.
    //      Turning the check off is what makes the error count mean anything
    var comp = CSharpCompilation.Create("all", new[] { tree }, game_refs,
      IgnoreAccessibility(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    //NOTE: parses and binds, which is the whole type check - it writes no IL, and the
    //      withheld bhl assembly means this compilation could not emit any anyway
    var sw_bind = System.Diagnostics.Stopwatch.StartNew();
    var all = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    sw_bind.Stop();
    _o.WriteLine($"roslyn: emit source {sw_emit.ElapsedMilliseconds} ms," +
      $" parse {sw_parse.ElapsedMilliseconds} ms, bind {sw_bind.ElapsedMilliseconds} ms");
    var errs = all.Where(d => !d.GetMessage().Contains("Missing")).ToList();

    //NOTE: the generated code belongs in the game assembly the way the generated bindings do.
    //      Accessibility is turned off above so that being outside one costs nothing, but the
    //      game's own bhl assembly is still withheld - the test process has its own, and two
    //      would collide - so every mention of a bhl type reads as a missing reference
    int outside = errs.Count(d => d.Id == "CS0122" || d.Id == "CS0012");
    _o.WriteLine($"lines: {src.Split('\n').Length}, errors: {errs.Count - outside}" +
      $" (+{outside} from the withheld bhl assembly," +
      $" +{all.Count - errs.Count} from bhl's own Enumerator and FiberRef)");
    foreach(var g in errs.Where(d => d.Id != "CS0122" && d.Id != "CS0012")
      .GroupBy(d => d.Id + ": " + d.GetMessage())
      .OrderByDescending(g => g.Count()).Take(10))
      _o.WriteLine($"  {g.Count(),5}  {g.Key}");

    var dump = Environment.GetEnvironmentVariable("BHL_GAME_DUMP");
    if(dump != null)
    {
      var lines = src.Split('\n');
      var grep = Environment.GetEnvironmentVariable("BHL_GAME_GREP");
      if(grep != null)
        for(int i = 0; i < lines.Length; ++i)
          if(lines[i].Contains(grep))
            _o.WriteLine($"  >@{i+1}: {lines[i].Trim()}");

      int ctx = int.TryParse(Environment.GetEnvironmentVariable("BHL_GAME_CTX"), out var c) ? c : 0;
      foreach(var d in errs.Where(d => (d.Id + ": " + d.GetMessage()).Contains(dump)).Take(30))
      {
        int at = d.Location.GetLineSpan().StartLinePosition.Line;
        for(int i = Math.Max(0, at - ctx); i <= Math.Min(lines.Length - 1, at + ctx); ++i)
          _o.WriteLine($"  {(i == at ? ">" : " ")}@{i+1}: {lines[i].Trim()}");
      }
    }
  }

  //NOTE: the type itself first, then what it extends - a name is answered by the nearest
  //      declaration that has it
  static IEnumerable<string> Ancestry(Symbol s)
  {
    var seen = new HashSet<string>();
    var queue = new Queue<Symbol>();
    queue.Enqueue(s);
    while(queue.Count > 0)
    {
      var at = queue.Dequeue();
      if(at == null || !seen.Add(at.name))
        continue;
      yield return at.name;

      if(at is ClassSymbol cl)
      {
        queue.Enqueue(cl.super_class);
        for(int i = 0; i < cl.implements.Count; ++i)
          queue.Enqueue(cl.implements[i]);
      }
      else if(at is InterfaceSymbol ifs)
        for(int i = 0; i < ifs.inherits.Count; ++i)
          queue.Enqueue(ifs.inherits[i]);
    }
  }

  static bool Bcl(INamedTypeSymbol t)
  {
    string ns = t.ContainingNamespace?.ToDisplayString() ?? "";
    return ns == "System" || ns.StartsWith("System.") || ns.StartsWith("Microsoft.");
  }

  //NOTE: Roslyn has no public way to say it - the flag is internal, so it is set by hand
  static CSharpCompilationOptions IgnoreAccessibility(CSharpCompilationOptions o)
  {
    var m = typeof(CSharpCompilationOptions).GetMethod("WithTopLevelBinderFlags",
      System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    var t = typeof(CSharpCompilation).Assembly
      .GetType("Microsoft.CodeAnalysis.CSharp.BinderFlags");
    var f = t?.GetField("IgnoreAccessibility",
      System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
    if(m == null || f == null)
      return o;
    return (CSharpCompilationOptions)m.Invoke(o, new[] { f.GetValue(null) });
  }

  static Syn.AttributeSyntax AttrOf(Syn.MemberDeclarationSyntax m, string name)
  {
    return m.AttributeLists.SelectMany(l => l.Attributes)
      .FirstOrDefault(a => a.Name.ToString() == name);
  }

  //NOTE: the first string literal, which is what every one of these attributes names - the
  //      BHL name, the C# member or the operator
  static string StrArgOf(Syn.AttributeSyntax a)
  {
    return a?.ArgumentList?.Arguments
      .Select(x => x.Expression as Syn.LiteralExpressionSyntax)
      .FirstOrDefault(l => l != null && l.Token.Value is string)?.Token.ValueText;
  }

  //NOTE: a declared member is the C# one of the same name unless [BhlNative] says otherwise,
  //      and the attributes say how it is called rather than which member it is
  static void ReadDeclMember(string bhl_type, INamedTypeSymbol cs, INamedTypeSymbol decl,
    Syn.MemberDeclarationSyntax mem, Dictionary<string, NativeManifest.Entry> bound)
  {
    string name;
    Syn.ParameterListSyntax ps = null;
    bool has_body = false;
    if(mem is Syn.MethodDeclarationSyntax md)
    {
      name = md.Identifier.Text;
      ps = md.ParameterList;
      has_body = md.Body != null || md.ExpressionBody != null;
    }
    else if(mem is Syn.PropertyDeclarationSyntax pd)
      name = pd.Identifier.Text;
    else
      return;

    var op = AttrOf(mem, "BhlOp");
    var e = new NativeManifest.Entry() {
      member = StrArgOf(AttrOf(mem, "BhlNative")) ?? name,
      defaults = ps == null ? null : DefaultsOf(ps) };

    if(op != null)
    {
      e.kind = NativeManifest.Kind.Op;
      e.member = StrArgOf(op);
      e.type = decl.ToDisplayString();
    }
    //NOTE: a declaration may carry the implementation itself - a static method taking the
    //      instance first, which is the whole of what the generator would call
    else if(has_body)
    {
      e.kind = NativeManifest.Kind.SelfArg;
      e.type = decl.ToDisplayString();
    }
    else if(AttrOf(mem, "BhlStatic") != null)
    {
      e.kind = NativeManifest.Kind.Static;
      e.type = cs.ToDisplayString();
    }
    else
      e.kind = NativeManifest.Kind.Member;

    bound[bhl_type + "." + name] = e;
  }

  //NOTE: a default the binding declares is the C# one, bar [BhlDefault] where BHL wants a
  //      value C# can't spell as a parameter default
  static string[] DefaultsOf(Syn.ParameterListSyntax ps)
  {
    //NOTE: in default order, which is what the emitter counts in - the parameters before the
    //      first one with a default, the instance of a self_arg among them, are not in it
    var res = new List<string>();
    foreach(var p in ps.Parameters)
    {
      var d = p.AttributeLists.SelectMany(l => l.Attributes)
        .FirstOrDefault(a => a.Name.ToString() == "BhlDefault");
      if(d == null && p.Default == null)
        continue;
      res.Add(d != null ? StrArgOf(d) : p.Default.Value.ToString());
    }
    return res.Count > 0 ? res.ToArray() : null;
  }

  static string Qualify(string expr, Dictionary<string, INamedTypeSymbol> by_name)
  {
    INamedTypeSymbol t;
    //NOTE: a binding file spells its defaults with its own usings, which the generated code
    //      has none of - 'default(Vector3)' and 'M3Pos.None' both name a type to qualify
    var d = System.Text.RegularExpressions.Regex.Match(expr, @"^default\(([A-Za-z_]\w*)\)$");
    if(d.Success && by_name.TryGetValue(d.Groups[1].Value, out t))
      return "default(" + t.ToDisplayString() + ")";

    var m = System.Text.RegularExpressions.Regex.Match(expr, @"^([A-Za-z_]\w*)\.");
    if(m.Success && by_name.TryGetValue(m.Groups[1].Value, out t))
      return t.ToDisplayString() + expr.Substring(m.Groups[1].Value.Length);
    return expr;
  }




  //NOTE: BHL's int is a long and its float a double, enums included - a member that is
  //      anything else in C# has to be converted back, be it an enum, an int or a class with
  //      a conversion operator, which is what the binding's own shim does by hand
  static bool NeedsConv(IType bhl, ITypeSymbol cs)
  {
    if(bhl == null || cs == null)
      return false;
    //NOTE: a BHL array is a List<T> on this side; a binding may hand back any IList<T>, and
    //      the one it hands back is a List<T> - but only a cast says so
    if(bhl is ArrayTypeSymbol)
      return !(cs is INamedTypeSymbol lt &&
        lt.ConstructedFrom?.ToDisplayString() == "System.Collections.Generic.List<T>");
    if(bhl == Types.Int || bhl is EnumSymbolScript || bhl is EnumSymbolNative)
      return cs.SpecialType != SpecialType.System_Int64;
    if(bhl == Types.Float)
      return cs.SpecialType != SpecialType.System_Double;
    return false;
  }

  static IType BhlTypeOf(Symbol m)
  {
    if(m is FieldSymbol f)
      return f.type.Get();
    return (m as FuncSymbol)?.GetReturnType();
  }

  static string CastOf(ITypeSymbol t)
  {
    //NOTE: what BHL calls an int may be a C# enum, and the cast it needs is to itself
    if(t.TypeKind == TypeKind.Enum)
      return t.ToDisplayString();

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

  //NOTE: the same conversion the other way round - a BHL long or an enum item, which is a
  //      plain C# int literal, into whatever the parameter really is
  static string[] CastsOf(IEnumerable<IParameterSymbol> ps, Symbol owner)
  {
    var fn = owner as FuncSymbol;
    var l = ps.Select((p, i) =>
      NeedsConv(fn?.TryGetArg(i)?.type.Get(), p.Type) ? p.Type.ToDisplayString() : null)
      .ToArray();
    return l.Any(c => c != null) ? l : null;
  }

  //NOTE: the BHL symbol's own arity is the only way to tell which overload was bound - a
  //      SetLocalPosition(Vector3) bound as one arg is not the SetLocalPosition(x, y, z)
  //NOTE: C# has overloads BHL never bound, so the arguments pick one - and when they still
  //      can't, every candidate agreeing on the casts is just as good an answer
  static bool Compatible(IType bhl, ITypeSymbol cs)
  {
    bool str = cs.SpecialType == SpecialType.System_String;
    bool boo = cs.SpecialType == SpecialType.System_Boolean;
    if(bhl == Types.String)
      return str;
    if(bhl == Types.Bool)
      return boo;
    return !str && !boo;
  }

  static string[] CastsOfMember(INamedTypeSymbol cs, string name, int args,
    out ITypeSymbol ret, Symbol owner, int skip = 0)
  {
    return CastsOfMember(cs, name, args, out ret, owner, skip, out _);
  }

  static string[] CastsOfMember(INamedTypeSymbol cs, string name, int args,
    out ITypeSymbol ret, Symbol owner, int skip, out string[] names)
  {
    ret = null;
    names = null;

    var found = new List<ISymbol>();
    for(var t = cs; t != null && found.Count == 0; t = t.BaseType)
      found.AddRange(t.GetMembers(name).Where(x => Fits(x, args)));
    if(found.Count == 0)
      foreach(var i in cs.AllInterfaces)
        found.AddRange(i.GetMembers(name).Where(x => Fits(x, args)));

    if(found.Count == 0)
      return null;

    if(found.Count > 1)
    {
      var fn = owner as FuncSymbol;
      var fit = found.OfType<IMethodSymbol>().Where(m =>
        m.Parameters.Skip(skip).Select((p, i) => Compatible(fn?.TryGetArg(i)?.type.Get(), p.Type))
          .All(ok => ok)).ToList();
      if(fit.Count == 1)
        found = new List<ISymbol>() { fit[0] };
    }

    if(found[0] is IFieldSymbol f)
    {
      ret = f.Type;
      return CastOf(f.Type) == null ? null : new[] { CastOf(f.Type) };
    }
    if(found[0] is IPropertySymbol pr)
    {
      ret = pr.Type;
      return CastOf(pr.Type) == null ? null : new[] { CastOf(pr.Type) };
    }

    var casts = found.OfType<IMethodSymbol>()
      .Select(m => CastsOf(m.Parameters.Skip(skip), owner)).ToList();
    //NOTE: an overload the arguments didn't settle still answers when they all say the same
    if(casts.Count == 0 || casts.Any(c => !SameCasts(c, casts[0])))
      return null;

    var only = found.OfType<IMethodSymbol>().ToList();
    if(only.Count == 1)
      names = only[0].Parameters.Skip(skip).Select(p => p.Name).ToArray();

    var rets = found.OfType<IMethodSymbol>().Select(m => m.ReturnType).ToList();
    if(rets.All(r => SymbolEqualityComparer.Default.Equals(r, rets[0])))
      ret = rets[0];
    return casts[0];
  }

  static bool SameCasts(string[] a, string[] b)
  {
    if(a == null || b == null)
      return a == b;
    return a.Length == b.Length && a.Zip(b, (x, y) => x == y).All(ok => ok);
  }


  //NOTE: the name alone isn't the member - an overload of a different arity is a different
  //      binding, and taking it hides the self-arg helper the declaration really meant
  //NOTE: an overload set is picked apart by the arguments, the instance alone is not enough
  static bool HelperFits(CSharpCompilation probe, Func<IType, INamedTypeSymbol> cs_of,
    IMethodSymbol h, Symbol owner, INamedTypeSymbol self_ty, int args)
  {
    if(!Arity(h, args + 1) ||
       !probe.ClassifyConversion(self_ty, h.Parameters[0].Type).IsImplicit)
      return false;

    var fn = owner as FuncSymbol;
    for(int i = 0; i < args; ++i)
    {
      var ct = cs_of(fn?.TryGetArg(i)?.type.Get());
      if(ct != null && !probe.ClassifyConversion(ct, h.Parameters[i + 1].Type).IsImplicit)
        return false;
    }
    return true;
  }

  static bool Arity(IMethodSymbol m, int args)
  {
    return m.Parameters.Length >= args && m.Parameters.Skip(args).All(p => p.IsOptional);
  }

  static bool Fits(ISymbol s, int args)
  {
    if(s is IMethodSymbol m)
      return Arity(m, args);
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
