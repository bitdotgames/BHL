using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Syn = Microsoft.CodeAnalysis.CSharp.Syntax;

namespace bhl.spike.clr
{

// Builds a Types out of the binding declarations alone - no bindings DLL, no generated
// registration. What the front end wants of a native is its signature; the Val plumbing the
// generated registration exists for is the VM's business, and there is no VM here.
//
// The declarations are the same ones the generator reads: '[BhlClass(typeof(X))] interface Y'
// for a type and '[BhlBind] public static' for a function.
public class DeclBindings
{
  public readonly List<string> warnings = new List<string>();
  //NOTE: every C# type a signature named and nothing could be made of - the measure of what
  //      the declarations do not yet say
  public readonly HashSet<string> unresolved = new HashSet<string>();
  //NOTE: which C# type each BHL name was built from - two assemblies can hold a namesake,
  //      and only the thing that bound it knows which one it meant
  public readonly Dictionary<string, INamedTypeSymbol> types =
    new Dictionary<string, INamedTypeSymbol>();

  Types _ts;
  CSharpCompilation _comp;

  //NOTE: the front end asks whether a field can be read and written, not how - the how is the
  //      VM's, and there is none here
  //NOTE: the front end asks whether the type can be made, not how
  static readonly VM.ClassCreator NEW =
    delegate(VM.ExecState exec, ref Val v, IType type) { };

  static readonly FieldSymbol.FieldGetter GET =
    delegate(VM.ExecState exec, Val v, ref Val res, FieldSymbol fld) { };
  static readonly FieldSymbol.FieldSetter SET =
    delegate(VM.ExecState exec, ref Val v, Val nv, FieldSymbol fld) { };

  //NOTE: a BHL symbol per C# type, which is how one signature names another's type
  readonly Dictionary<ITypeSymbol, Symbol> _bhl = new Dictionary<ITypeSymbol, Symbol>(
    SymbolEqualityComparer.Default);

  class Decl
  {
    public string name;
    public INamedTypeSymbol cs;
    public Syn.TypeDeclarationSyntax syntax;
    public SemanticModel model;
    public Syn.AttributeSyntax attr;
    public Symbol sym;
    public List<ProxyType> implements;
    public string super;
    public List<string> impl = new List<string>();
  }

  readonly List<Decl> _decls = new List<Decl>();
  readonly HashSet<string> _known = new HashSet<string>();
  //NOTE: the types a wholesale namespace holds - a declaration may name one too, and then it
  //      is both declared and data
  readonly HashSet<INamedTypeSymbol> _data = new HashSet<INamedTypeSymbol>(
    SymbolEqualityComparer.Default);
  readonly HashSet<ITypeSymbol> _converting = new HashSet<ITypeSymbol>(
    SymbolEqualityComparer.Default);

  //NOTE: the generated half of a game's surface - config classes a schema produced, which
  //      carry no declaration of their own. Their binding rule is the namespace they are in,
  //      which only the host knows
  string[] _wholesale = new string[0];

  public static Types Build(IEnumerable<string> files, IEnumerable<MetadataReference> refs,
    out DeclBindings self, params string[] wholesale_namespaces)
  {
    self = new DeclBindings() { _wholesale = wholesale_namespaces ?? new string[0] };
    return self.Run(files, refs);
  }

  Types Run(IEnumerable<string> files, IEnumerable<MetadataReference> refs)
  {
    _ts = new Types();

    var trees = files.Select(f =>
      CSharpSyntaxTree.ParseText(System.IO.File.ReadAllText(f), path: f)).ToList();
    _comp = CSharpCompilation.Create("decls", trees, refs);

    //NOTE: an enum is not declared anywhere - a signature naming one is the whole of its
    //      declaration, and so is a script saying 'M3Chips.red'. They are taken wholesale
    Enums();
    //NOTE: the types first and their fields later - a config class holds declared types too,
    //      and those are not built yet
    Wholesale();

    foreach(var t in trees)
      Collect(t, _comp.GetSemanticModel(t));

    //NOTE: a declaration may name a type nobody declared - the generator would bind it from
    //      elsewhere, here it is simply not there, and claiming it breaks the hierarchy
    foreach(var d in _decls)
      _known.Add(d.name);

    foreach(var d in _decls)
      Resolve(d);
    BreakCycles();

    //NOTE: in two passes, so a signature can name a type declared further down
    foreach(var d in _decls)
      Create(d);
    foreach(var d in _decls)
      Members(d);
    WholesaleFields();
    foreach(var d in _decls)
      Inherit(d);
    foreach(var d in _decls)
      (d.sym as ClassSymbol)?.Setup();

    foreach(var t in trees)
    {
      var model = _comp.GetSemanticModel(t);
      Globals(t, model);
      CoroClasses(t, model);
    }

    return _ts;
  }

  void Enums()
  {
    var seen = new HashSet<string>();
    void Walk(INamespaceSymbol ns)
    {
      foreach(var t in ns.GetTypeMembers())
      {
        if(t.TypeKind != TypeKind.Enum || t.DeclaredAccessibility != Accessibility.Public ||
           !seen.Add(t.Name))
          continue;

        var en = new EnumSymbolNative(new Origin(), t.Name, null);
        foreach(var m in t.GetMembers().OfType<IFieldSymbol>())
        {
          if(!m.HasConstantValue)
            continue;
          //NOTE: a flag enum over an unsigned type runs past what BHL's item holds, and
          //      wrapping it keeps the same bits
          long l = m.ConstantValue is ulong ul
            ? unchecked((long)ul) : Convert.ToInt64(m.ConstantValue);
          int v = unchecked((int)l);
          en.Define(new EnumItemSymbol(new Origin(), m.Name, v));
        }
        _ts.ns.Define(en);
        _bhl[t] = en;
        types[t.Name] = t;
      }
      foreach(var c in ns.GetNamespaceMembers())
        Walk(c);
    }
    Walk(_comp.GlobalNamespace);
  }

  //NOTE: in two passes like the declarations, so one config class can name another
  void Wholesale()
  {
    if(_wholesale.Length == 0)
      return;

    var found = new List<INamedTypeSymbol>();
    foreach(var n in _wholesale)
    {
      var ns = _comp.GlobalNamespace;
      foreach(var part in n.Split('.'))
      {
        ns = ns?.GetNamespaceMembers().FirstOrDefault(x => x.Name == part);
        if(ns == null)
          break;
      }
      if(ns == null)
      {
        warnings.Add("namespace '" + n + "' not found");
        continue;
      }
      //NOTE: a generated config class may sit inside another one
      void Take(INamedTypeSymbol t)
      {
        //NOTE: a config type may be a struct as readily as a class - both are just data
        if((t.TypeKind == TypeKind.Class || t.TypeKind == TypeKind.Struct) &&
           t.DeclaredAccessibility == Accessibility.Public &&
           t.Arity == 0 && _ts.ns.Resolve(t.Name) == null)
          found.Add(t);
        foreach(var nested in t.GetTypeMembers())
          Take(nested);
      }
      foreach(var t in ns.GetTypeMembers())
        Take(t);
      foreach(var t in ns.GetTypeMembers())
        if((t.TypeKind == TypeKind.Class || t.TypeKind == TypeKind.Struct) &&
           _ts.ns.Resolve(t.Name) != null)
          warnings.Add("config class '" + t.Name + "' is already taken");
    }

    foreach(var t in found)
      _data.Add(t);

    var made = new List<(INamedTypeSymbol, ClassSymbolNative)>();
    foreach(var t in found)
    {
      bool based = t.BaseType != null && found.Contains(t.BaseType, SymbolEqualityComparer.Default);
      //NOTE: a config class is data, and a script builds one with new()
      var cl = new ClassSymbolNative(new Origin(), t.Name,
        based ? new ProxyType(_ts, t.BaseType.Name) : new ProxyType(), new List<ProxyType>(),
        NEW);
      _ts.ns.Define(cl);
      _bhl[t] = cl;
      types[t.Name] = t;
      made.Add((t, cl));
      _made.Add((t, cl));
    }

    foreach(var (t, cl) in made)
    {
    }
  }

  readonly List<(INamedTypeSymbol, ClassSymbolNative)> _made =
    new List<(INamedTypeSymbol, ClassSymbolNative)>();

  void WholesaleFields()
  {
    var d = new Decl() { name = "<wholesale>" };
    foreach(var (t, cl) in _made)
    {
      Fields(t, cl, d);
      cl.Setup();
    }
  }

  //NOTE: a config class is data - every public member of it is a field BHL can read
  void Fields(INamedTypeSymbol t, ClassSymbolNative cl, Decl d)
  {
    foreach(var m in t.GetMembers())
    {
      if(m.DeclaredAccessibility != Accessibility.Public || m.IsStatic ||
         ((IScope)cl).Resolve(m.Name) != null)
        continue;
      var mt = (m as IFieldSymbol)?.Type ?? (m as IPropertySymbol)?.Type;
      if(mt == null)
        continue;
      var bt = Bhl(mt, null, d, false);
      if(bt != null)
        cl.Define(new FieldSymbol(new Origin(), m.Name, new ProxyType(bt), GET, SET));
    }
  }

  void Collect(SyntaxTree tree, SemanticModel model)
  {
    foreach(var td in tree.GetRoot().DescendantNodes().OfType<Syn.TypeDeclarationSyntax>())
    {
      var attr = Attr(td, "BhlClass") ?? Attr(td, "BhlInterface");
      var tof = attr?.ArgumentList?.Arguments.Select(a => a.Expression)
        .OfType<Syn.TypeOfExpressionSyntax>().FirstOrDefault();
      var cs = tof == null ? null : model.GetTypeInfo(tof.Type).Type as INamedTypeSymbol;
      if(cs == null)
        continue;

      _decls.Add(new Decl() { name = Str(attr) ?? td.Identifier.Text, cs = cs,
        syntax = td, model = model, attr = attr });
    }
  }

  //NOTE: the base and the interfaces are the declaration's own, which is how BHL sees the
  //      hierarchy - the C# one has links BHL was never told about. They are named rather
  //      than resolved, since the one being named may not be built yet
  void Resolve(Decl d)
  {
    foreach(var b in d.syntax.BaseList?.Types ?? Enumerable.Empty<Syn.BaseTypeSyntax>())
    {
      var other = _decls.FirstOrDefault(x => x.syntax.Identifier.Text == b.Type.ToString());
      if(other == null || other.name == d.name)
        continue;
      if(other.attr.Name.ToString() == "BhlClass" && d.super == null)
        d.super = other.name;
      else
        d.impl.Add(other.name);
    }

    //NOTE: one declared elsewhere is named outright, '[BhlClass(Parent = "X")]'
    d.super = d.super ?? Named(d.attr, "Parent");
    if(d.super != null && (d.super == d.name || !_known.Contains(d.super)))
    {
      warnings.Add("'" + d.name + "' names an unusable parent '" + d.super + "'");
      d.super = null;
    }

    foreach(var n in NamedArr(d.attr, "Implements") ?? NamedArr(d.attr, "Inherits") ??
      new string[0])
    {
      if(_known.Contains(n) && n != d.name)
        d.impl.Add(n);
      else
        warnings.Add("'" + d.name + "' names an unusable interface '" + n + "'");
    }
  }

  //NOTE: two declarations can name each other - C# reads them as separate hierarchies, BHL
  //      as one chain, and a chain that loops never finishes being set up
  void BreakCycles()
  {
    var by_name = new Dictionary<string, Decl>();
    foreach(var d in _decls)
      if(!by_name.ContainsKey(d.name))
        by_name[d.name] = d;

    foreach(var d in _decls)
    {
      var seen = new HashSet<string>() { d.name };
      for(var at = d; at?.super != null; )
      {
        if(!seen.Add(at.super))
        {
          warnings.Add("'" + at.name + "' parents a cycle through '" + at.super + "'");
          at.super = null;
          break;
        }
        by_name.TryGetValue(at.super, out at);
      }
    }
  }

  void Create(Decl d)
  {
    if(_ts.ns.Resolve(d.name) != null)
    {
      warnings.Add("duplicate type '" + d.name + "'");
      return;
    }

    var implements = d.impl.Distinct().Select(n => new ProxyType(_ts, n)).ToList();

    if(d.attr.Name.ToString() == "BhlInterface")
      d.sym = new InterfaceSymbolNative(new Origin(), d.name,
        d.super != null ? implements.Prepend(new ProxyType(_ts, d.super)).ToList() : implements);
    else
      d.sym = new ClassSymbolNative(new Origin(), d.name,
        d.super != null ? new ProxyType(_ts, d.super) : new ProxyType(), implements,
        //NOTE: '[BhlClass(New = true)]' - BHL may say new() for it
        Flag(d.attr, "New") ? NEW : null);

    d.implements = implements;
    _ts.ns.Define(d.sym);
    _bhl[d.cs] = d.sym;
    types[d.name] = d.cs;
  }

  //NOTE: BHL wants every interface method on the class itself; the declaration leaves it to
  //      C# interface inheritance, so they are copied down here
  void Inherit(Decl d)
  {
    if(!(d.sym is ClassSymbolNative cl) || d.implements == null)
      return;

    foreach(var pt in d.implements)
    {
      var ifs = pt.Get() as InterfaceSymbol;
      if(ifs == null)
        continue;
      foreach(var m in Flatten(ifs))
        if(((IScope)cl).Resolve(m.name) == null)
          cl.Define(Copy(m));
    }
  }

  static IEnumerable<Symbol> Flatten(InterfaceSymbol ifs)
  {
    foreach(var m in (IEnumerable<Symbol>)ifs)
      yield return m;
    for(int i = 0; i < ifs.inherits.Count; ++i)
      foreach(var m in Flatten(ifs.inherits[i]))
        yield return m;
  }

  static Symbol Copy(Symbol s)
  {
    if(s is FuncSymbol f)
    {
      var args = new List<FuncArgSymbol>();
      for(int i = 0; i < f.GetTotalArgsNum(); ++i)
      {
        var a = f.TryGetArg(i);
        args.Add(new FuncArgSymbol(a.name, a.type, a.is_ref));
      }
      return new FuncSymbolNative(new Origin(), f.name,
        (f as FuncSymbolNative)?.attribs ?? FuncAttrib.None, f.signature.return_type,
        f.GetDefaultArgsNum(), null, args.ToArray());
    }
    var fld = (FieldSymbol)s;
    return new FieldSymbol(new Origin(), fld.name, fld.type, GET, SET);
  }

  void Members(Decl d)
  {
    if(d.sym == null)
      return;

    foreach(var mem in d.syntax.Members)
    {
      if(mem is Syn.PropertyDeclarationSyntax pd)
      {
        var t = Bhl(d.model.GetTypeInfo(pd.Type).Type, pd, d);
        if(t == null)
          continue;
        Define(d, new FieldSymbol(new Origin(), pd.Identifier.Text, new ProxyType(t), GET, SET));
        continue;
      }

      if(!(mem is Syn.MethodDeclarationSyntax md))
        continue;

      var fn = Func(d, md, md.Identifier.Text, SelfSkip(d, md));
      if(fn != null)
        Define(d, fn);
    }

    //NOTE: a declaration may name a config class, which says what it is but not what it holds
    if(d.sym is ClassSymbolNative dcl && _data.Contains(d.cs))
      Fields(d.cs, dcl, d);
  }

  //NOTE: a declaration may carry the implementation itself - a static method taking the
  //      instance first, which is not an argument BHL ever passes
  static int SelfSkip(Decl d, Syn.MethodDeclarationSyntax md)
  {
    bool has_body = md.Body != null || md.ExpressionBody != null;
    return has_body && md.ParameterList.Parameters.Count > 0 &&
      Attr(md, "BhlStatic") == null && Attr(md, "BhlOp") == null ? 1 : 0;
  }

  void Define(Decl d, Symbol s)
  {
    var scope = (IScope)d.sym;
    if(scope.Resolve(s.name) != null)
      return;
    if(d.sym is ClassSymbolNative cl)
      cl.Define(s);
    else if(d.sym is InterfaceSymbolNative ifs)
      ifs.Define(s);
  }

  void Globals(SyntaxTree tree, SemanticModel model)
  {
    var d = new Decl() { model = model, name = "<global>" };
    foreach(var md in tree.GetRoot().DescendantNodes().OfType<Syn.MethodDeclarationSyntax>())
    {
      var b = Attr(md, "BhlBind");
      if(b == null || !md.Modifiers.Any(k => k.ValueText == "static"))
        continue;

      string name = Str(b) ?? md.Identifier.Text;
      if(_ts.ns.Resolve(name) != null)
        continue;

      var fn = Func(d, md, name, 0);
      if(fn != null)
        _ts.ns.Define(fn);
    }
  }

  //NOTE: a coroutine may be a class of its own rather than a method - BHL calls it by the
  //      class's name and its arguments are the ones Init takes
  void CoroClasses(SyntaxTree tree, SemanticModel model)
  {
    var d = new Decl() { model = model, name = "<coro>" };
    foreach(var td in tree.GetRoot().DescendantNodes().OfType<Syn.TypeDeclarationSyntax>())
    {
      var a = Attr(td, "BhlCoroutine");
      if(a == null)
        continue;

      string name = Str(a) ?? td.Identifier.Text;
      if(_ts.ns.Resolve(name) != null)
        continue;

      var init = td.Members.OfType<Syn.MethodDeclarationSyntax>()
        .FirstOrDefault(m => m.Identifier.Text == "Init");

      //NOTE: what the coro hands back is the out parameter of its Exec - 'bool Exec(out T r)'
      //      ticks while it says true and leaves the value in r
      var outp = td.Members.OfType<Syn.MethodDeclarationSyntax>()
        .FirstOrDefault(m => m.Identifier.Text == "Exec")?.ParameterList.Parameters
        .FirstOrDefault(p => p.Modifiers.Any(k => k.ValueText == "out"));

      var returns = TypeArg(a, model, "Returns") ??
        (outp == null ? null : model.GetTypeInfo(outp.Type).Type);
      var ret = returns == null ? Types.Void : Bhl(returns, td, d, false);
      if(ret == null)
      {
        warnings.Add("coro '" + name + "' returns an unmapped type");
        continue;
      }

      if(init == null)
      {
        _ts.ns.Define(new FuncSymbolNative(new Origin(), name, FuncAttrib.Coro,
          new ProxyType(ret), 0, null));
        continue;
      }

      var fn = Func(d, init, name, 0, FuncAttrib.Coro, ret);
      if(fn != null)
        _ts.ns.Define(fn);
      else
        warnings.Add("coro '" + name + "' takes an unmapped argument");
    }
  }

  FuncSymbolNative Func(Decl d, Syn.MethodDeclarationSyntax md, string name, int skip,
    FuncAttrib extra = FuncAttrib.None, IType force_ret = null)
  {
    var attribs = extra;
    var coro = Attr(md, "BhlCoroutine");

    IType ret;
    var rts = d.model.GetTypeInfo(md.ReturnType).Type;
    //NOTE: a coro says what it returns in the attribute, or hands back something that can be
    //      awaited - which is what 'async BhlTask<T>' is, and the only marker those carry
    var returns = coro == null ? null : TypeArg(coro, d.model, "Returns");
    bool awaitable = IsAwaitable(rts, out var awaited);

    if(returns != null)
      ret = Bhl(returns, md, d);
    else if(awaitable)
      ret = awaited == null ? Types.Void : Bhl(awaited, md, d, false);
    else if(coro != null)
      ret = Types.Void;
    else
      ret = Bhl(rts, md, d);

    if(force_ret != null)
      ret = force_ret;
    if(ret == null)
      return null;

    if(coro != null || awaitable)
      attribs |= FuncAttrib.Coro;

    var args = new List<FuncArgSymbol>();
    int defaults = 0;
    for(int i = skip; i < md.ParameterList.Parameters.Count; ++i)
    {
      var p = md.ParameterList.Parameters[i];
      var pts = d.model.GetTypeInfo(p.Type).Type;

      //NOTE: the binding's own handle on the VM, which BHL never passes
      string pfull = pts?.ToDisplayString();
      if(pfull == "bhl.VM.ExecState" || pfull == "bhl.VM")
        continue;

      if(p.Modifiers.Any(k => k.ValueText == "params"))
        attribs |= FuncAttrib.VariadicArgs;

      var at = Bhl(pts, p, d);
      if(at == null)
        return null;

      if(p.Default != null || PAttr(p, "BhlDefault") != null)
        ++defaults;
      else if(defaults > 0)
        //NOTE: BHL counts its defaults from the end, so one in the middle is not a shape it
        //      can carry - the generator would have reordered or refused it too
        return null;

      args.Add(new FuncArgSymbol(p.Identifier.Text, new ProxyType(at),
        p.Modifiers.Any(k => k.ValueText == "ref")));
    }

    return new FuncSymbolNative(new Origin(), name, attribs, new ProxyType(ret), defaults,
      null, args.ToArray());
  }

  //NOTE: a coro hands back something that can be awaited, or the VM's own Coroutine - the
  //      value BHL sees is what the await would produce
  static bool IsAwaitable(ITypeSymbol t, out ITypeSymbol awaited)
  {
    awaited = null;
    if(t == null)
      return false;

    if(t.ToDisplayString() == "bhl.Coroutine")
      return true;

    bool has = t.GetMembers("GetAwaiter").OfType<IMethodSymbol>()
      .Any(m => m.Parameters.Length == 0);
    if(!has)
      return false;

    if(t is INamedTypeSymbol nt && nt.TypeArguments.Length == 1)
      awaited = nt.TypeArguments[0];
    return true;
  }

  //NOTE: what a C# type is in BHL. An attribute overrides it where the two have nothing in
  //      common - a func pointer is a VM.FuncPtr on one side and a signature on the other
  IType Bhl(ITypeSymbol t, SyntaxNode at, Decl d, bool top = true)
  {
    //NOTE: only where it is written - carrying it into the element type would keep replacing
    //      the type with itself
    if(top)
    {
      var over = at is Syn.ParameterSyntax ps ? PAttr(ps, "BhlType") : Attr(at, "BhlType");
      var tof = over == null ? null : TypeArg(over, d.model, null);
      if(tof != null)
        t = tof;
      //NOTE: '[BhlType("IList")]' names a BHL type outright, which is how a binding says it
      //      wants the class where the default would give an array
      else if(over != null && Str(over) != null)
        return _ts.ns.Resolve(Str(over)) as IType;
    }

    if(t == null)
      return null;

    switch(t.SpecialType)
    {
      case SpecialType.System_Void: return Types.Void;
      case SpecialType.System_Boolean: return Types.Bool;
      case SpecialType.System_String: return Types.String;
      case SpecialType.System_Single: case SpecialType.System_Double: return Types.Float;
      case SpecialType.System_SByte: case SpecialType.System_Byte:
      case SpecialType.System_Int16: case SpecialType.System_UInt16:
      case SpecialType.System_Int32: case SpecialType.System_UInt32:
      case SpecialType.System_Int64: case SpecialType.System_UInt64:
        return Types.Int;
    }

    //NOTE: an untyped list holds anything, so BHL gets an '[]any' it can write a literal
    //      into. The declared IList class is still reachable by naming it with [BhlType] -
    //      which is what that attribute is there for. A map has no literal to take, so it
    //      stays the declared class
    if(t.ToDisplayString() == "System.Collections.IList")
      return _ts.TArr(new ProxyType(Types.Any)).Get();

    if(_bhl.TryGetValue(t, out var known))
      return known as IType;

    //NOTE: the VM's own two - a Val is whatever it holds, which is BHL's 'any', and an IType
    //      is what typeof() hands back
    string full = t.ToDisplayString();
    if(full == "bhl.Val")
      return Types.Any;
    if(full == "bhl.IType")
      return Types.Type;

    if(t is IArrayTypeSymbol arr)
    {
      var it = Bhl(arr.ElementType, at, d, false);
      return it == null ? null : _ts.TArr(new ProxyType(it)).Get();
    }

    if(t is INamedTypeSymbol nt)
    {
      //NOTE: a tuple is several values, which is what BHL calls a multi-return
      if(nt.IsTupleType)
      {
        var items = new List<ProxyType>();
        foreach(var f in nt.TupleElements)
        {
          var ft = Bhl(f.Type, at, d, false);
          if(ft == null)
            return null;
          items.Add(new ProxyType(ft));
        }
        return new TupleType(items.ToArray());
      }

      string open = nt.ConstructedFrom?.ToDisplayString();

      if(IsList(nt, out var elem))
      {
        var it = Bhl(elem, at, d, false);
        return it == null ? null : _ts.TArr(new ProxyType(it)).Get();
      }

      if(open == "System.Collections.Generic.IDictionary<TKey, TValue>" ||
         open == "System.Collections.Generic.Dictionary<TKey, TValue>")
      {
        var k = Bhl(nt.TypeArguments[0], at, d, false);
        var v = Bhl(nt.TypeArguments[1], at, d, false);
        return k == null || v == null ? null
          : _ts.TMap(new ProxyType(k), new ProxyType(v)).Get();
      }

      //NOTE: a delegate is what BHL calls a func type, and the only one it can read off C#
      if(nt.TypeKind == TypeKind.Delegate && nt.DelegateInvokeMethod != null)
      {
        var inv = nt.DelegateInvokeMethod;
        var fret = Bhl(inv.ReturnType, at, d, false);
        if(fret == null)
          return null;
        var sig = new List<bhl.ScopeExtensions.TypeArg>();
        foreach(var p in inv.Parameters)
        {
          var pt = Bhl(p.Type, at, d, false);
          if(pt == null)
            return null;
          sig.Add(new ProxyType(pt));
        }
        //NOTE: a func pointer is marked where it is declared, since the delegate itself has
        //      nothing to say about yielding
        bool is_coro = at is Syn.ParameterSyntax cp && PAttr(cp, "BhlCoroutine") != null;
        return _ts.TFunc(is_coro, new ProxyType(fret), sig.ToArray()).Get();
      }
    }

    //NOTE: a wrapper that converts to a primitive is that primitive as far as BHL is
    //      concerned - a localised string is still a string. Two can convert to each other,
    //      so each is looked at once
    if(_converting.Add(t))
    {
      try
      {
        foreach(var conv in t.GetMembers("op_Implicit").OfType<IMethodSymbol>())
        {
          var to = Bhl(conv.ReturnType, at, d, false);
          if(to == Types.String || to == Types.Int || to == Types.Float || to == Types.Bool)
            return to;
        }
      }
      finally { _converting.Remove(t); }
    }

    unresolved.Add(t.ToDisplayString());
    return null;
  }

  static bool IsList(INamedTypeSymbol nt, out ITypeSymbol elem)
  {
    elem = null;
    for(var b = nt; b != null; b = b.BaseType)
    {
      string open = b.ConstructedFrom?.ToDisplayString();
      if(open == "System.Collections.Generic.List<T>")
      {
        elem = b.TypeArguments[0];
        return true;
      }
    }
    string self = nt.ConstructedFrom?.ToDisplayString();
    if(self == "System.Collections.Generic.IList<T>" ||
       self == "System.Collections.Generic.IReadOnlyList<T>")
    {
      elem = nt.TypeArguments[0];
      return true;
    }
    return false;
  }

  static Syn.AttributeSyntax Attr(SyntaxNode n, string name)
  {
    var m = n as Syn.MemberDeclarationSyntax;
    return m?.AttributeLists.SelectMany(l => l.Attributes)
      .FirstOrDefault(a => a.Name.ToString() == name);
  }

  static Syn.AttributeSyntax PAttr(Syn.ParameterSyntax p, string name)
  {
    return p.AttributeLists.SelectMany(l => l.Attributes)
      .FirstOrDefault(a => a.Name.ToString() == name);
  }

  static IEnumerable<Syn.AttributeArgumentSyntax> Args(Syn.AttributeSyntax a)
  {
    return a.ArgumentList?.Arguments ??
      (IEnumerable<Syn.AttributeArgumentSyntax>)Array.Empty<Syn.AttributeArgumentSyntax>();
  }

  static string Str(Syn.AttributeSyntax a)
  {
    return a?.ArgumentList?.Arguments
      .Select(x => x.Expression as Syn.LiteralExpressionSyntax)
      .FirstOrDefault(l => l != null && l.Token.Value is string)?.Token.ValueText;
  }

  //NOTE: 'typeof(X)' - the first one when no name is given, the named one otherwise
  static ITypeSymbol TypeArg(Syn.AttributeSyntax a, SemanticModel model, string name)
  {
    foreach(var arg in Args(a))
    {
      if(name != null && arg.NameEquals?.Name.Identifier.Text != name)
        continue;
      if(name == null && arg.NameEquals != null)
        continue;
      if(arg.Expression is Syn.TypeOfExpressionSyntax tof)
        return model.GetTypeInfo(tof.Type).Type;
    }
    return null;
  }

  static bool Flag(Syn.AttributeSyntax a, string name)
  {
    foreach(var arg in Args(a))
      if(arg.NameEquals?.Name.Identifier.Text == name)
        return arg.Expression.ToString() == "true";
    return false;
  }

  static string Named(Syn.AttributeSyntax a, string name)
  {
    foreach(var arg in Args(a))
      if(arg.NameEquals?.Name.Identifier.Text == name &&
         arg.Expression is Syn.LiteralExpressionSyntax l && l.Token.Value is string s)
        return s;
    return null;
  }

  static string[] NamedArr(Syn.AttributeSyntax a, string name)
  {
    foreach(var arg in Args(a))
    {
      if(arg.NameEquals?.Name.Identifier.Text != name)
        continue;
      var init = (arg.Expression as Syn.ImplicitArrayCreationExpressionSyntax)?.Initializer ??
                 (arg.Expression as Syn.ArrayCreationExpressionSyntax)?.Initializer;
      if(init == null)
        continue;
      return init.Expressions.OfType<Syn.LiteralExpressionSyntax>()
        .Where(l => l.Token.Value is string).Select(l => l.Token.ValueText).ToArray();
    }
    return null;
  }
}

}
