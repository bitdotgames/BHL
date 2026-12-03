using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;

namespace bhl.spike.clr
{

// What a BHL symbol is in C#. The emitter needs one thing a binding symbol doesn't carry: the
// C# member behind it. UnityBHL's BindGen already knows it - MethodDecl.Target/Name/Native,
// FieldDecl.Native, ClassDecl.NativeType - so it can write this file out and the emitter can
// read it without the two ever referencing each other.
//
// A class's own C# type isn't here: ClassSymbolNative already carries it, BindGen passes
// typeof(T) when it constructs one.
public class NativeManifest
{
  //NOTE: how the call is spelled, not just which member it is - the same type and member
  //      name mean four different pieces of C# depending on this
  public static class Kind
  {
    //NOTE: a global func, "Type.Member(a)"
    public const string Func = "func";
    //NOTE: an instance member, "inst.Member(a)"
    public const string Member = "member";
    //NOTE: a static helper taking the instance first, "Type.Member(inst, a)" - UnityBHL's
    //      SelfArgType and HasBody
    public const string SelfArg = "self_arg";
    //NOTE: a static method of the class, "Type.Member(a)" - UnityBHL's IsStatic
    public const string Static = "static";
    //NOTE: an operator, "(a == b)" - UnityBHL's Op, where member is the operator itself
    public const string Op = "op";
    //NOTE: a coroutine native, which isn't a call at all
    public const string Coro = "coro";
    //NOTE: not a call - the C# type behind a native class, for when the symbol has no
    //      System.Type. A binding parsed from C# source has none, its typeof(..) was skipped
    public const string Type = "type";
  }

  public class Entry
  {
    //NOTE: the BHL path, "nat_add" or "Unit.Damage"
    public string bhl;
    //NOTE: see Kind. Absent means Member, which is what a plain binding is
    public string kind;
    //NOTE: the declaring type, needed by every kind but Member
    public string type;
    //NOTE: the C# member, which [BhlNative] may have renamed away from the BHL one
    public string member;
    //NOTE: one per argument, the C# type to cast to or null - BHL's int is a long and its
    //      float a double, so a binding taking int or float needs narrowing at the call. A
    //      field has one, used when writing to it
    public string[] casts;
    //NOTE: one per argument, the C# parameter's own name - BHL may have bound it under a
    //      different one, and a call that skips a default has to name the rest
    public string[] names;
    //NOTE: set when the C# result isn't the BHL type either, so reading it back needs a cast
    //      the other way - an int, a float or an enum where BHL says int
    public string ret;
    //NOTE: one per default argument, in the order the binding declares them - a native's
    //      default lives in its shim, where C# may have none of its own
    public string[] defaults;
    //NOTE: of a Type entry: the C# type is a struct, which no null fits and which has no
    //      operator== to compare one with
    public bool val_type;

    public string KindOrDefault => kind ?? Kind.Member;
  }

  public List<Entry> entries = new List<Entry>();

  [JsonIgnore]
  Dictionary<string, Entry> _by_path;

  public void Add(string bhl, string kind, string type, string member, string[] casts = null,
    string ret = null, bool val_type = false, string[] defaults = null, string[] names = null)
  {
    entries.Add(new Entry() { bhl = bhl, kind = kind, type = type, member = member,
      casts = casts, ret = ret, val_type = val_type, defaults = defaults, names = names });
    _by_path = null;
  }

  public Entry Find(string bhl)
  {
    if(_by_path == null)
    {
      _by_path = new Dictionary<string, Entry>();
      foreach(var e in entries)
        _by_path[e.bhl] = e;
    }

    Entry res;
    return _by_path.TryGetValue(bhl, out res) ? res : null;
  }

  //NOTE: the C# type to narrow to at a call site, or null when the generated code's own type
  //      already fits - BHL's int is a long and its float a double
  public static string CastFor(Type t)
  {
    //NOTE: BHL's typeof() is a type symbol and a native taking System.Type needs the type itself
    if(t == typeof(Type))
      return TO_TYPE;

    //NOTE: an enum's type code is its underlying one, and the cast it needs is to itself
    if(t.IsEnum)
      return t.FullName?.Replace("+", ".");

    switch(Type.GetTypeCode(t))
    {
      case TypeCode.Single: return "float";
      case TypeCode.Int32: return "int";
      case TypeCode.UInt32: return "uint";
      case TypeCode.Int16: return "short";
      case TypeCode.UInt16: return "ushort";
      case TypeCode.Byte: return "byte";
      case TypeCode.SByte: return "sbyte";
      case TypeCode.UInt64: return "ulong";
      case TypeCode.Decimal: return "decimal";
      default: return null;
    }
  }

  public static string[] CastsFor(ParameterInfo[] ps, int skip = 0)
  {
    var casts = new string[ps.Length - skip];
    bool any = false;
    for(int i = skip; i < ps.Length; ++i)
    {
      casts[i - skip] = CastFor(ps[i].ParameterType);
      any |= casts[i - skip] != null;
    }
    return any ? casts : null;
  }

  //NOTE: CastFor knows the types BHL shares with C#; this is for the rest - a class with a
  //      conversion operator is what BHL calls an int just as much as an enum is, and it
  //      converts both ways by its own name
  //NOTE: a cast, or a conversion named with a leading '@' where no cast would do
  public const string TO_TYPE = "@type";

  //NOTE: a coro native whose Init wants the VM's state - the generated code has one of its
  //      own to hand it, the rest need no VM at all
  public const string THE_EXEC = "@exec";

  static string ConvFor(IType bhl, Type cs)
  {
    if(cs == null)
      return null;

    string c = CastFor(cs);
    if(c != null)
      return c;

    Type want = null;
    if(bhl == Types.Int || bhl is EnumSymbolScript || bhl is EnumSymbolNative)
      want = typeof(long);
    else if(bhl == Types.Float)
      want = typeof(double);

    return want != null && cs != want ? cs.FullName?.Replace("+", ".") : null;
  }

  const BindingFlags ANY = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static |
    BindingFlags.FlattenHierarchy;

  //NOTE: the symbol says the member is a BHL float, never whether the C# one is a float or a
  //      double, so the narrowing can only come from the type itself
  static bool HasMember(Type host, Symbol member, string name)
  {
    if(member is FieldSymbol)
    {
      var ft = host.GetField(name, ANY)?.FieldType ??
               host.GetProperty(name, ANY)?.PropertyType;
      return ft != null && Representable(ft);
    }

    return FindMember(host, member as FuncSymbol, name) != null;
  }

  //NOTE: the one C# method a binding can mean - an overloaded name is left to the stack,
  //      the narrowing it needs would be a guess
  static MethodInfo FindMember(Type host, FuncSymbol fs, string name)
  {
    int args = fs?.GetTotalArgsNum() ?? 0;

    MethodInfo found = null;
    foreach(var mi in host.GetMethods(ANY))
    {
      if(mi.Name != name || mi.GetParameters().Length != args ||
         !Fits(mi.GetParameters(), fs) || !Shaped(mi, fs))
        continue;
      if(found != null)
        return null;
      found = mi;
    }
    return found;
  }

  const string BHL_CLASS = "BhlClassAttribute";
  const string BHL_NATIVE = "BhlNativeAttribute";

  static Dictionary<Type, Type> _decls;

  //NOTE: the decl a generator read a native class from, by the type it was declared for
  static Type DeclOf(Type host)
  {
    if(_decls == null)
    {
      _decls = new Dictionary<Type, Type>();
      foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
      {
        Type[] types;
        try { types = asm.GetTypes(); }
        catch(ReflectionTypeLoadException e) { types = e.Types; }

        foreach(var t in types)
        {
          if(t == null)
            continue;
          var h = AttrArg(CustomAttributeData.GetCustomAttributes(t), BHL_CLASS) as Type;
          if(h != null)
            _decls[h] = t;
        }
      }
    }

    Type decl;
    return _decls.TryGetValue(host, out decl) ? decl : null;
  }

  //NOTE: a binding may rename a member - the symbol keeps the BHL name and nothing else, but
  //      the decl says which C# one it meant
  static string RenamedTo(Type host, string bhl_name)
  {
    var decl = DeclOf(host);
    if(decl == null)
      return null;

    foreach(var mem in decl.GetMembers(ANY))
    {
      if(mem.Name != bhl_name)
        continue;
      var n = AttrArg(CustomAttributeData.GetCustomAttributes(mem), BHL_NATIVE) as string;
      //NOTE: a rename spelled with parens is a call the decl makes, not a member to name
      return n != null && !n.Contains("(") ? n : null;
    }
    return null;
  }

  static object AttrArg(IList<CustomAttributeData> attrs, string name)
  {
    foreach(var a in attrs)
      if(a.AttributeType.Name == name && a.ConstructorArguments.Count > 0)
        return a.ConstructorArguments[0].Value;
    return null;
  }

  //NOTE: a cast narrows a value where it stands, never the elements inside a collection - a
  //      native whose shape needs one deeper than the top level goes through the stack
  static bool Representable(Type t)
  {
    if(t == null || !t.IsGenericType)
      return true;
    foreach(var a in t.GetGenericArguments())
      if(CastFor(a) != null || !Representable(a))
        return false;
    return true;
  }

  //NOTE: the emitter writes a concrete List<..> for a BHL array, which an IList<..> result
  //      does not fit - a parameter is fine, a List goes into an IList
  static bool FitsReturn(IType bhl, Type cs)
  {
    if(bhl is TupleType tup && cs.IsGenericType)
    {
      var items = cs.GetGenericArguments();
      if(items.Length != tup.Count)
        return false;
      for(int i = 0; i < tup.Count; ++i)
        if(!FitsReturn(tup[i].Get(), items[i]))
          return false;
      return true;
    }

    if(!(bhl is ArrayTypeSymbol))
      return true;

    for(var c = cs; c != null; c = c.BaseType)
      if(c.IsGenericType && c.GetGenericTypeDefinition() == typeof(List<>))
        return true;
    return false;
  }

  //NOTE: a RefcList is pooled and the VM owns its life - a binding hands one out inside a Val
  //      that retains it and returns it to the pool on release. A direct call does neither,
  //      so the list is recycled while still in use and surfaces somewhere else entirely
  static bool Pooled(Type t)
  {
    if(t == null)
      return false;
    if(t.IsGenericType && t.GetGenericTypeDefinition() == typeof(RefcList<>))
      return true;
    if(!t.IsGenericType)
      return false;
    foreach(var a in t.GetGenericArguments())
      if(Pooled(a))
        return true;
    return false;
  }

  static bool Shaped(MethodInfo m, FuncSymbol fs)
  {
    if(!Representable(m.ReturnType) || !FitsReturn(fs?.GetReturnType(), m.ReturnType))
      return false;

    //NOTE: a RefcList the VM would have pooled is simply not returned to it here - which
    //      costs a pool miss, not correctness. It was refused once over a corruption that
    //      turned out to be a shared ExecState across the bot's parallel seeds

    //NOTE: a binding's default lives in its shim, so a call leaving the argument out has
    //      nothing to pass unless the C# parameter carries one of its own
    int defs = fs?.GetDefaultArgsNum() ?? 0;
    var ps = m.GetParameters();
    for(int i = ps.Length - defs; i < ps.Length; ++i)
      if(i >= 0 && !ps[i].IsOptional)
        return false;

    foreach(var p in m.GetParameters())
      if(!Representable(p.ParameterType))
        return false;
    return true;
  }

  //NOTE: a BHL Type argument is an IType at runtime, so a same-named native member taking
  //      anything else is a different method - the binding calls a decl taking the symbol
  static bool Fits(ParameterInfo[] ps, FuncSymbol fs)
  {
    for(int i = 0; i < ps.Length; ++i)
      if(fs.signature.arg_types[i].Get() == Types.Type &&
         !typeof(IType).IsAssignableFrom(ps[i].ParameterType))
        return false;
    return true;
  }

  static string[] CastsOf(Type host, Symbol member, string name, out string ret)
  {
    ret = null;
    if(member is FieldSymbol fld)
    {
      var t = host.GetField(name, ANY)?.FieldType ??
              host.GetProperty(name, ANY)?.PropertyType;
      string c = ConvFor(fld.type.Get(), t);
      //NOTE: a field is read and written through the same C# type
      ret = c;
      return c == null ? null : new[] { c };
    }

    var found = FindMember(host, member as FuncSymbol, name);
    if(found == null)
      return null;
    ret = ConvFor((member as FuncSymbol)?.GetReturnType(), found.ReturnType);
    return CastsFor(found.GetParameters());
  }

  //NOTE: built from a Types whose bindings were registered for real - a compiled bindings
  //      assembly keeps its typeof(..), unlike the same sources read by the front end, where
  //      it sits behind #if !BHL_FRONT and never reaches the parser
  public static NativeManifest FromTypes(Types ts)
  {
    var m = new NativeManifest();
    Walk(ts.ns, m);
    return m;
  }

  static void Walk(Namespace ns, NativeManifest m)
  {
    foreach(var s in ns)
    {
      if(s is Namespace child)
      {
        Walk(child, m);
        continue;
      }

      //NOTE: BHL's own builtins are native classes too, but their BHL names are deliberately
      //      not the C# ones - string.Count is Length - and the emitter knows them already
      //NOTE: a global [BhlBind] is a public static method of the bindings' own class, in the
      //      namespace its generated shim lives in. Found by reflection rather than declared,
      //      the way a coroutine's class is - a rename simply is not found, and the call
      //      falls back to the stack
      if(s is FuncSymbolNative gfn && !gfn.attribs.HasFlag(FuncAttrib.Coro))
      {
        var mi = FindNativeFunc(gfn);
        if(mi != null && Shaped(mi, gfn))
        {
          string ret_conv = ConvFor(gfn.GetReturnType(), mi.ReturnType);
          var ps = mi.GetParameters();
          //NOTE: the C# parameter names, so a call that leaves a default out can name the rest
          var names = new string[ps.Length];
          for(int i = 0; i < ps.Length; ++i)
            names[i] = ps[i].Name;
          m.Add(gfn.name, Kind.Func, mi.DeclaringType.FullName.Replace("+", "."), mi.Name,
            CastsFor(ps), ret_conv, names: names);
        }
        continue;
      }

      //NOTE: a [BhlCoroutine] native is a C# class named after the BHL func - that is how the
      //      attribute works - and the generated shim sits in the same namespace as the class.
      //      Its declaring type is reachable through the binding's own callback
      if(s is FuncSymbolNative fn && fn.attribs.HasFlag(FuncAttrib.Coro))
      {
        var coro_cls = FindCoroClass(fn);
        if(coro_cls != null)
        {
          //NOTE: a [BhlCoroutine] is plain C# underneath - Init takes the arguments, Exec
          //      says whether it is still running and hands back the value through an out,
          //      Cleanup ends it. Driving that needs no VM at all, so the shapes go here
          var init = PickInit(coro_cls);
          var ex = coro_cls.GetMethod("Exec");
          string[] icasts = null;
          string[] inames = null;
          //NOTE: the same rule a plain native follows - a BHL default the C# parameter
          //      hasn't got leaves a call with nothing to pass, so that one goes through
          //      the shim, which knows the value
          //NOTE: and the rest of what a plain native is held to - an element that needs
          //      narrowing cannot be narrowed inside a list, and a result has to fit the
          //      type the generated code declares for it
          if(init != null)
          {
            foreach(var ip in init.GetParameters())
            {
              if(!Representable(ip.ParameterType))
              {
                init = null;
                break;
              }
            }
          }

          if(init != null && ex != null && ex.GetParameters().Length == 1 &&
             !FitsReturn(fn.GetReturnType(),
               ex.GetParameters()[0].ParameterType.GetElementType()))
            init = null;

          if(init != null)
          {
            var dps = init.GetParameters();
            int defs = fn.GetDefaultArgsNum();
            for(int i = dps.Length - defs; i < dps.Length; ++i)
            {
              if(i >= 0 && !dps[i].IsOptional)
              {
                init = null;
                break;
              }
            }
          }

          if(init != null)
          {
            var ips = init.GetParameters();
            icasts = CastsFor(ips) ?? new string[ips.Length];
            inames = new string[ips.Length];
            for(int i = 0; i < ips.Length; ++i)
              inames[i] = ips[i].Name;
            if(ips.Length > 0 && ips[0].ParameterType == typeof(VM.ExecState))
              icasts[0] = THE_EXEC;
          }

          //NOTE: 'bool Exec()' or 'bool Exec(out T)' - the second is one that returns
          string exec_out = null;
          if(init != null && ex != null && ex.GetParameters().Length == 1)
            exec_out = CsName(ex.GetParameters()[0].ParameterType.GetElementType());

          m.Add(ScopeExtensions.GetFullTypePath((Symbol)fn).ToString(), Kind.Coro,
            coro_cls.FullName.Replace("+", "."), fn.name,
            casts: icasts, ret: exec_out, names: inames);
        }
        continue;
      }

      //NOTE: a native interface is a type to the emitter the same way a native class is
      //NOTE: tested on the symbol rather than on a cast - which of these are native classes
      //      differs between bhl versions, and a cast that cannot match is a compile error
      if(!(s is ClassSymbolNative) && !(s is InterfaceSymbolNative))
        continue;
      if(!(s is INativeType nat) || nat.GetNativeType() == null ||
         s is StringSymbol || s is ArrayTypeSymbol || s is MapTypeSymbol)
        continue;

      string path = ScopeExtensions.GetFullTypePath((Symbol)s).ToString();
      m.Add(path, Kind.Type, nat.GetNativeType().FullName.Replace("+", "."), null,
        val_type: nat.GetNativeType().IsValueType);

      if(!(s is IEnumerable<Symbol> members_of))
        continue;

      //shortcut: a member keeps the name it was bound under, which a generator renaming one
      //          would have to correct - the symbol doesn't record what it renamed
      foreach(var member in members_of)
      {
        if(!(member is FuncSymbolNative || member is FieldSymbol))
          continue;

        //NOTE: a binding may be named after nothing in particular - its body can be anything
        //      the host wrote. Claiming a C# member that isn't there turns a call that would
        //      have gone through the stack into one that doesn't compile
        //NOTE: not a member of the C# type - the port calls a static taking the instance
        //NOTE: the C# name, which may not be the BHL one the symbol carries
        string real = member.name;
        if(!HasMember(nat.GetNativeType(), member, real))
          real = RenamedTo(nat.GetNativeType(), member.name);

        if(real == null || !HasMember(nat.GetNativeType(), member, real))
        {
          if(member is FuncSymbol mfs)
          {
            var self = FindDeclared(path + "." + member.name) ??
              FindSelfArg(nat.GetNativeType(), mfs,
              (member as FuncSymbolNative)?.cb?.Method?.DeclaringType?.Namespace,
              path + "." + member.name);
            if(self != null && Shaped(self, mfs))
            {
              var sps = self.GetParameters();
              var snames = new string[sps.Length];
              for(int i = 0; i < sps.Length; ++i)
                snames[i] = sps[i].Name;
              m.Add(path + "." + member.name, Kind.SelfArg,
                self.DeclaringType.FullName.Replace("+", "."), self.Name,
                CastsFor(sps), ConvFor(mfs.GetReturnType(), self.ReturnType), names: snames);
            }
          }
          continue;
        }

        var casts = CastsOf(nat.GetNativeType(), member, real, out var ret);
        m.Add(path + "." + member.name, Kind.Member, null, real, casts, ret);
      }
    }
  }

  //NOTE: a declared pairing is authoritative - looked up on its own rather than as a tie
  //      break inside the search, which would gate a statement behind the guesses it exists
  //      to overrule
  static MethodInfo FindDeclared(string bhl_path)
  {
    foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
    {
      Type[] types;
      try { types = asm.GetTypes(); }
      catch(ReflectionTypeLoadException e) { types = e.Types; }

      foreach(var t in types)
      {
        if(t == null)
          continue;
        foreach(var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
          if(ClrForOf(m) == bhl_path)
            return m;
        }
      }
    }
    return null;
  }

  //NOTE: found by the attribute's name rather than its type - the assertion belongs next to
  //      the C# it is about, and neither this nor bhl should have to reference wherever that
  //      lives. Only needed where reflection cannot tell two candidates apart
  const string CLR_FOR = "BhlClrForAttribute";

  static string ClrForOf(MethodInfo m)
  {
    foreach(var a in m.GetCustomAttributes(false))
    {
      if(a.GetType().Name != CLR_FOR)
        continue;
      var p = a.GetType().GetProperty("Path");
      if(p != null)
        return p.GetValue(a) as string;
    }
    return null;
  }

  //NOTE: a member a generated port calls as a static taking the instance first - an extension
  //      method, or a decl's own static helper. Reflection again rather than a declaration:
  //      same name, the owning type first, and the binding's arity after it
  static MethodInfo FindSelfArg(Type host, FuncSymbol fs, string ns, string bhl_path)
  {
    if(ns == null)
      return null;

    int want = fs.GetTotalArgsNum() + 1;

    MethodInfo found = null;
    foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
    {
      Type[] types;
      try { types = asm.GetTypes(); }
      catch(ReflectionTypeLoadException e) { types = e.Types; }

      foreach(var t in types)
      {
        //NOTE: a static class, or a [BhlClass] decl - whose helpers are statics of an interface
        if(t == null || !((t.IsClass && t.IsAbstract && t.IsSealed) || t.IsInterface))
          continue;

        foreach(var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
          if(m.Name != fs.name || m.IsGenericMethod)
            continue;
          var ps = m.GetParameters();
          if(ps.Length != want || !ps[0].ParameterType.IsAssignableFrom(host))
            continue;
          //NOTE: a declared pairing settles it, whatever else is in scope
          if(ClrForOf(m) == bhl_path)
            return m;
          if(found != null)
            return null;
          found = m;
        }
      }
    }
    return found;
  }

  //NOTE: the shim's namespace says where to look; the binding's own arity disambiguates an
  //      overload, and anything still ambiguous is left to the stack rather than guessed at
  static MethodInfo FindNativeFunc(FuncSymbolNative fn)
  {
    var ns = fn.cb?.Method?.DeclaringType?.Namespace;
    if(ns == null)
      return null;

    int want = fn.GetTotalArgsNum();

    MethodInfo found = null;
    foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
    {
      Type[] types;
      try { types = asm.GetTypes(); }
      catch(ReflectionTypeLoadException e) { types = e.Types; }

      foreach(var t in types)
      {
        if(t == null || t.Namespace != ns)
          continue;

        foreach(var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
          if(m.Name != fn.name || m.IsGenericMethod || m.GetParameters().Length != want)
            continue;
          //NOTE: a declared pairing settles it, whatever else is in scope
          if(ClrForOf(m) == fn.name)
            return m;
          if(found != null)
            return null;
          found = m;
        }
      }
    }
    return found;
  }

  //NOTE: by the shim's namespace first, since two assemblies may both have a 'Wait'
  //NOTE: a name C# will take - FullName spells a generic the runtime's way, with a backtick
  //      and an assembly qualified argument list
  public static string CsName(Type t)
  {
    if(t == null)
      return null;

    if(t.IsArray)
      return CsName(t.GetElementType()) + "[]";

    if(!t.IsGenericType)
      return t.FullName?.Replace("+", ".");

    string def = t.GetGenericTypeDefinition().FullName ?? "";
    int tick = def.IndexOf('`');
    if(tick > 0)
      def = def.Substring(0, tick);

    var args = new List<string>();
    foreach(var a in t.GetGenericArguments())
      args.Add(CsName(a));

    return def.Replace("+", ".") + "<" + string.Join(", ", args) + ">";
  }

  //NOTE: the typed one, not the shim's Init(ExecState, FuncArgsInfo) that pops the stack
  static MethodInfo PickInit(Type coro_cls)
  {
    foreach(var mi in coro_cls.GetMethods(BindingFlags.Public | BindingFlags.Instance))
    {
      if(mi.Name != "Init")
        continue;
      var ps = mi.GetParameters();
      //NOTE: the shim's own, which pops the arguments off the stack rather than taking them
      if(ps.Length == 2 && ps[0].ParameterType == typeof(VM.ExecState) &&
         ps[1].ParameterType == typeof(FuncArgsInfo))
        continue;
      return mi;
    }
    return null;
  }

  static Type FindCoroClass(FuncSymbolNative fn)
  {
    var ns = fn.cb?.Method?.DeclaringType?.Namespace;

    Type found = null;
    foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
    {
      Type[] types;
      try { types = asm.GetTypes(); }
      catch(ReflectionTypeLoadException e) { types = e.Types; }

      foreach(var t in types)
      {
        if(t == null || t.Name != fn.name || !typeof(Coroutine).IsAssignableFrom(t))
          continue;
        if(ns != null && t.Namespace == ns)
          return t;
        found = found ?? t;
      }
    }
    return found;
  }

  public string ToJson()
  {
    return JsonConvert.SerializeObject(this, Formatting.Indented);
  }

  public static NativeManifest FromJson(string json)
  {
    return JsonConvert.DeserializeObject<NativeManifest>(json);
  }
}

}
