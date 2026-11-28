using System;
using System.Collections.Generic;
using System.Reflection;

namespace bhl.spike.clr
{

// No bindings: a plain C# type is handed over as is, every public static method whose
// signature maps onto BHL's types becomes callable. The VM reaches them through a stack shim
// built here, the CLR emitter calls them outright - one declaration, two backends.
// Today a binding is written against the VM's stack only, which leaves generated code no
// choice but to borrow a stack too - and that measured at 1.8x the VM where a direct call is
// 145x. See tests/test_clr_natives.cs.
//NOTE: a static method whose first parameter is an already registered type, bound as a method
//      of that type - the way to add one to a type you don't own. UnityBHL spells this
//      Script.<Class>_<Name>(self, ..) and names it in the members list
[AttributeUsage(AttributeTargets.Method)]
public sealed class BhlSelfAttribute : Attribute {}

//NOTE: optional, and only to rename
[AttributeUsage(AttributeTargets.Method)]
public sealed class BhlFuncAttribute : Attribute
{
  public readonly string name;

  public BhlFuncAttribute(string name = null)
  {
    this.name = name;
  }
}

public static class BhlNatives
{
  //NOTE: kept here rather than on FuncSymbolNative, which leaves the VM untouched
  static Dictionary<FuncSymbolNative, MethodInfo> _methods =
    new Dictionary<FuncSymbolNative, MethodInfo>();

  //NOTE: what the emitter consumes - reflection is one way to produce it, BindGen reading
  //      [BhlClass] declarations is another
  static Dictionary<Types, NativeManifest> _manifests = new Dictionary<Types, NativeManifest>();

  public static NativeManifest ManifestOf(Types ts)
  {
    NativeManifest m;
    if(!_manifests.TryGetValue(ts, out m))
      _manifests[ts] = m = new NativeManifest();
    return m;
  }


  public static MethodInfo MethodOf(FuncSymbolNative n)
  {
    MethodInfo m;
    return _methods.TryGetValue(n, out m) ? m : null;
  }

  //NOTE: per Types, since each one gets its own symbols - a C# type already handed over to
  //      this Types, so another one can take it as an argument
  //shortcut: never pruned, so a long lived process accumulates an entry per Types
  static Dictionary<Types, Dictionary<Type, ClassSymbolNative>> _classes =
    new Dictionary<Types, Dictionary<Type, ClassSymbolNative>>();

  //NOTE: registering twice would define every member twice, which the VM only notices as a
  //      member index out of range much later
  static Dictionary<Types, HashSet<Type>> _done = new Dictionary<Types, HashSet<Type>>();

  static bool AlreadyDone(Types ts, Type host)
  {
    HashSet<Type> set;
    if(!_done.TryGetValue(ts, out set))
      _done[ts] = set = new HashSet<Type>();
    return !set.Add(host);
  }

  //NOTE: a class is set up once every member it will ever have is defined - adding one
  //      afterwards leaves the member indices the bytecode was compiled against stale
  static Dictionary<Types, List<ClassSymbolNative>> _pending =
    new Dictionary<Types, List<ClassSymbolNative>>();

  //NOTE: what the scripts actually reached for, in the order the type checker found them.
  //      Native symbols are addressed by position (see ModuleIndexer), so the runtime has to
  //      register the very same types in the very same order - this list is that record
  static Dictionary<Types, List<Type>> _discovered = new Dictionary<Types, List<Type>>();

  public static IReadOnlyList<Type> DiscoveredIn(Types ts)
  {
    List<Type> l;
    return _discovered.TryGetValue(ts, out l) ? l : (IReadOnlyList<Type>)new List<Type>();
  }

  //NOTE: no registration at all - a name the script mentions is looked up in these assemblies
  //      and turned into symbols on the spot. This is what F# gets for free by having the CLR
  //      type system as its own
  public static void EnableLazy(Types ts, params Type[] roots)
  {
    var by_path = new Dictionary<string, Type>();
    var namespaces = new HashSet<string>();

    var seen_asm = new HashSet<Assembly>();
    foreach(var r in roots)
    {
      if(!seen_asm.Add(r.Assembly))
        continue;

      foreach(var t in r.Assembly.GetTypes())
      {
        if(!t.IsPublic || t.IsNested || t.Namespace == null)
          continue;

        by_path[t.Namespace + "." + t.Name] = t;

        //NOTE: every prefix is a namespace a script can walk through, "a", then "a.b"
        var parts = t.Namespace.Split('.');
        for(int i = 0; i < parts.Length; ++i)
          namespaces.Add(string.Join(".", parts, 0, i + 1));
      }
    }

    _discovered[ts] = new List<Type>();

    //NOTE: Define checks for a duplicate by resolving the name, which lands straight back
    //      here - so a name being made is off limits until it's made
    var making = new HashSet<string>();

    Func<Namespace, string, string, Symbol> resolve = null;
    resolve = (ns, prefix, name) =>
    {
      string path = prefix.Length == 0 ? name : prefix + "." + name;
      if(!making.Add(path))
        return null;

      try
      {
        Type t;
        if(by_path.TryGetValue(path, out t))
        {
          bool is_new = !ClassesOf(ts).ContainsKey(t);
          var cl = RegisterClass(ts, t, ns);
          //NOTE: nothing will be added to it later, so it can be set up right away
          Finish(ts);
          if(is_new)
            _discovered[ts].Add(t);
          return cl;
        }

        if(!namespaces.Contains(path))
          return null;

        //NOTE: a namespace of its own, which carries the prefix on to whatever it's asked for
        var child = new Namespace(ts.module, name);
        child.lazy_resolver = (n, nm) => resolve(n, path, nm);
        ns.Define(child);
        return child;
      }
      finally
      {
        making.Remove(path);
      }
    };

    ts.ns.lazy_resolver = (ns, name) => resolve(ns, "", name);
  }

  public static void Finish(Types ts)
  {
    List<ClassSymbolNative> pending;
    if(!_pending.TryGetValue(ts, out pending))
      return;

    foreach(var cl in pending)
      cl.Setup();
    pending.Clear();
  }

  static Dictionary<Type, ClassSymbolNative> ClassesOf(Types ts)
  {
    Dictionary<Type, ClassSymbolNative> m;
    if(!_classes.TryGetValue(ts, out m))
      _classes[ts] = m = new Dictionary<Type, ClassSymbolNative>();
    return m;
  }

  //shortcut: BHL's int is a C# long and its float a double, so a binding spells them that way
  //          and neither side needs a cast. Upgrade with conversions when int/float bindings
  //          have to be accepted as they are
  static bool TryBhlType(Types ts, Type t, out ProxyType pt)
  {
    pt = default;
    if(t == typeof(void)) pt = ts.T("void");
    else if(t == typeof(long) || t == typeof(int)) pt = ts.T("int");
    else if(t == typeof(double) || t == typeof(float)) pt = ts.T("float");
    else if(t == typeof(string)) pt = ts.T("string");
    else if(t == typeof(bool)) pt = ts.T("bool");
    else if(ClassesOf(ts).TryGetValue(t, out var cl)) pt = new ProxyType(cl);
    else return false;
    return true;
  }

  //NOTE: a C# value in and out of a Val. A struct boxes on the way in, which is what the
  //      VM's own ValHolder exists to avoid - the emitter's side never boxes either way
  //NOTE: the C# type to narrow to at a call site, or null when the generated code's own type
  //      already fits
  static string CastFor(Type t)
  {
    if(t == typeof(float)) return "float";
    if(t == typeof(int)) return "int";
    return null;
  }

  static string[] CastsFor(ParameterInfo[] ps, int skip = 0)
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

  static Val ToVal(Type t, object o, IType bhl_type)
  {
    if(t == typeof(long)) return Val.NewInt((long)o);
    if(t == typeof(int)) return Val.NewInt((int)o);
    if(t == typeof(double)) return Val.NewFlt((double)o);
    if(t == typeof(float)) return Val.NewFlt((float)o);
    if(t == typeof(bool)) return Val.NewBool((bool)o);
    if(t == typeof(string)) return Val.NewStr((string)o);
    return Val.NewObj(o, bhl_type);
  }

  static object FromVal(Type t, Val v)
  {
    if(t == typeof(long)) return (long)v.num;
    if(t == typeof(int)) return (int)v.num;
    if(t == typeof(double)) return v.num;
    if(t == typeof(float)) return (float)v.num;
    if(t == typeof(bool)) return v.bval;
    if(t == typeof(string)) return v.str;
    return v.obj;
  }

  static bool IsUsable(Types ts, MethodInfo m)
  {
    ProxyType _;
    if(m.IsGenericMethod || !TryBhlType(ts, m.ReturnType, out _))
      return false;
    foreach(var p in m.GetParameters())
      if(p.IsOut || p.ParameterType.IsByRef || !TryBhlType(ts, p.ParameterType, out _))
        return false;
    return true;
  }

  //NOTE: no attribute needed - every public member whose signature maps onto BHL's types is
  //      callable. [BhlFunc] only renames one
  public static void Register(Types ts, Type host)
  {
    if(AlreadyDone(ts, host))
      return;

    //NOTE: a static class has nothing to instantiate, so its methods become global funcs
    if(!(host.IsAbstract && host.IsSealed))
    {
      RegisterClass(ts, host);
      return;
    }

    var all = host.GetMethods(BindingFlags.Public | BindingFlags.Static);

    foreach(var m in all)
      if(m.GetCustomAttribute<BhlSelfAttribute>() != null)
        DefineSelfArg(ts, host, m);

    //NOTE: BHL has no overloading, so a name carrying more than one usable signature is
    //      ambiguous and left out rather than silently resolved to one of them
    var seen = new Dictionary<string, int>();
    foreach(var m in all)
    {
      if(!IsUsable(ts, m) || m.GetCustomAttribute<BhlSelfAttribute>() != null)
        continue;
      string n = m.GetCustomAttribute<BhlFuncAttribute>()?.name ?? m.Name;
      seen[n] = seen.TryGetValue(n, out var c) ? c + 1 : 1;
    }

    foreach(var m in all)
    {
      if(!IsUsable(ts, m) || m.GetCustomAttribute<BhlSelfAttribute>() != null)
        continue;

      string name = m.GetCustomAttribute<BhlFuncAttribute>()?.name ?? m.Name;
      if(seen[name] > 1)
        continue;

      var ps = m.GetParameters();
      var args = new FuncArgSymbol[ps.Length];
      for(int i = 0; i < ps.Length; ++i)
      {
        TryBhlType(ts, ps[i].ParameterType, out var pt);
        args[i] = new FuncArgSymbol(ps[i].Name, pt);
      }

      TryBhlType(ts, m.ReturnType, out var rt);
      var fn = new FuncSymbolNative(new Origin(), name, rt, Shim(m), args);

      ts.ns.Define(fn);
      _methods[fn] = m;
      ManifestOf(ts).Add(name, NativeManifest.Kind.Func, host.FullName.Replace("+", "."),
        m.Name, CastsFor(ps));
    }
  }

  //NOTE: the symbol is defined and remembered before its members are added, so a method of
  //      the type can take or return the type itself
  public static ClassSymbolNative RegisterClass(Types ts, Type host, Namespace into = null)
  {
    ClassSymbolNative existing;
    if(ClassesOf(ts).TryGetValue(host, out existing))
      return existing;
    AlreadyDone(ts, host);

    var ctor = host.GetConstructor(Type.EmptyTypes);
    var cl = new ClassSymbolNative(new Origin(), host.Name, host,
      delegate(VM.ExecState exec, ref Val v, IType type)
      {
        if(ctor == null && !host.IsValueType)
          throw new Exception("'" + host.Name + "' has no parameterless constructor");
        v.SetObj(Activator.CreateInstance(host), type);
      }
    );

    //NOTE: into its own namespace, or normal lookup never finds it again and the lazy
    //      resolver fires on every mention
    (into ?? ts.ns).Define(cl);
    ClassesOf(ts)[host] = cl;

    ManifestOf(ts).Add(ScopeExtensions.GetFullTypePath((Symbol)cl).ToString(), NativeManifest.Kind.Type,
      host.FullName.Replace("+", "."), null);

    foreach(var f in host.GetFields(BindingFlags.Public | BindingFlags.Instance))
      DefineField(ts, cl, f.FieldType, f.Name, f.Name,
        o => f.GetValue(o), (o, v) => f.SetValue(o, v));

    foreach(var p in host.GetProperties(BindingFlags.Public | BindingFlags.Instance))
    {
      if(p.GetIndexParameters().Length > 0 || p.GetMethod == null || !p.GetMethod.IsPublic)
        continue;
      var setter = p.SetMethod != null && p.SetMethod.IsPublic ? p : null;
      DefineField(ts, cl, p.PropertyType, p.Name, p.Name,
        o => p.GetValue(o), setter == null ? (Action<object, object>)null : (o, v) => p.SetValue(o, v));
    }

    DefineMethods(ts, cl, host.GetMethods(BindingFlags.Public | BindingFlags.Instance));

    List<ClassSymbolNative> pending;
    if(!_pending.TryGetValue(ts, out pending))
      _pending[ts] = pending = new List<ClassSymbolNative>();
    pending.Add(cl);

    return cl;
  }

  static void DefineField(Types ts, ClassSymbolNative cl, Type t, string name, string cs_member,
    Func<object, object> get, Action<object, object> set)
  {
    ProxyType pt;
    if(!TryBhlType(ts, t, out pt))
      return;

    var fld = new FieldSymbol(new Origin(), name, pt,
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol _)
      {
        v = ToVal(t, get(ctx.obj), pt.Get());
      },
      set == null ? (FieldSymbol.FieldSetter)null :
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol _)
      {
        //NOTE: a boxed struct is mutated through the box, so it has to go back into the Val
        var o = ctx.obj;
        set(o, FromVal(t, v));
        ctx.SetObj(o, ctx.type);
      }
    );
    cl.Define(fld);
    ManifestOf(ts).Add(ScopeExtensions.GetFullTypePath((Symbol)cl) + "." + name,
      NativeManifest.Kind.Member, null, cs_member,
      CastFor(t) == null ? null : new[] { CastFor(t) });
  }

  static void DefineMethods(Types ts, ClassSymbolNative cl, MethodInfo[] all)
  {
    var seen = new Dictionary<string, int>();
    foreach(var m in all)
    {
      if(m.IsSpecialName || !IsUsable(ts, m))
        continue;
      string n = m.GetCustomAttribute<BhlFuncAttribute>()?.name ?? m.Name;
      seen[n] = seen.TryGetValue(n, out var c) ? c + 1 : 1;
    }

    foreach(var m in all)
    {
      if(m.IsSpecialName || !IsUsable(ts, m))
        continue;

      string name = m.GetCustomAttribute<BhlFuncAttribute>()?.name ?? m.Name;
      if(seen[name] > 1)
        continue;

      var ps = m.GetParameters();
      var args = new FuncArgSymbol[ps.Length];
      for(int i = 0; i < ps.Length; ++i)
      {
        TryBhlType(ts, ps[i].ParameterType, out var apt);
        args[i] = new FuncArgSymbol(ps[i].Name, apt);
      }

      TryBhlType(ts, m.ReturnType, out var rt);
      var fn = new FuncSymbolNative(new Origin(), name, rt, InstanceShim(m, ps, rt), args);
      cl.Define(fn);
      _methods[fn] = m;
      ManifestOf(ts).Add(ScopeExtensions.GetFullTypePath((Symbol)cl) + "." + name,
        NativeManifest.Kind.Member, null, m.Name, CastsFor(ps));
    }
  }

  //NOTE: the instance is the static method's first argument rather than its receiver
  static void DefineSelfArg(Types ts, Type host, MethodInfo m)
  {
    var ps = m.GetParameters();
    if(ps.Length == 0 || !ClassesOf(ts).TryGetValue(ps[0].ParameterType, out var cl))
      throw new Exception("[BhlSelf] " + m.Name + ": first arg must be a registered type");

    if(!IsUsable(ts, m))
      throw new Exception("[BhlSelf] " + m.Name + ": signature doesn't map onto BHL's types");

    var args = new FuncArgSymbol[ps.Length - 1];
    for(int i = 1; i < ps.Length; ++i)
    {
      TryBhlType(ts, ps[i].ParameterType, out var apt);
      args[i - 1] = new FuncArgSymbol(ps[i].Name, apt);
    }

    TryBhlType(ts, m.ReturnType, out var rt);
    string name = m.GetCustomAttribute<BhlFuncAttribute>()?.name ?? m.Name;

    var fn = new FuncSymbolNative(new Origin(), name, rt,
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        var vals = new object[ps.Length];
        for(int i = ps.Length; i-- > 1;)
          vals[i] = FromVal(ps[i].ParameterType, exec.stack.PopRelease());
        vals[0] = exec.stack.PopRelease().obj;

        var res = m.Invoke(null, vals);
        if(m.ReturnType != typeof(void))
          exec.stack.Push(ToVal(m.ReturnType, res, rt.Get()));
        return null;
      },
      args);

    cl.Define(fn);
    _methods[fn] = m;
    ManifestOf(ts).Add(ScopeExtensions.GetFullTypePath((Symbol)cl) + "." + name,
      NativeManifest.Kind.SelfArg, host.FullName.Replace("+", "."), m.Name, CastsFor(ps, 1));
  }

  //NOTE: args come off the stack in reverse and the instance last, the way a hand written
  //      method binding does it
  static FuncSymbolNative.Cb InstanceShim(MethodInfo m, ParameterInfo[] ps, ProxyType rt)
  {
    return (VM.ExecState exec, FuncArgsInfo _) =>
    {
      var vals = new object[ps.Length];
      for(int i = ps.Length; i-- > 0;)
        vals[i] = FromVal(ps[i].ParameterType, exec.stack.PopRelease());

      var self = exec.stack.PopRelease().obj;
      var res = m.Invoke(self, vals);

      if(m.ReturnType != typeof(void))
        exec.stack.Push(ToVal(m.ReturnType, res, rt.Get()));

      return null;
    };
  }

  //NOTE: args come off the stack in reverse, the way every hand written binding does it
  static FuncSymbolNative.Cb Shim(MethodInfo m)
  {
    var ps = m.GetParameters();

    //NOTE: the shapes worth not boxing for - a generated shim would specialise every one of
    //      them, which is the point of generating it
    if(m.ReturnType == typeof(double) && ps.Length == 2 &&
       ps[0].ParameterType == typeof(double) && ps[1].ParameterType == typeof(double))
    {
      var d = (Func<double, double, double>)m.CreateDelegate(typeof(Func<double, double, double>));
      return (VM.ExecState exec, FuncArgsInfo _) =>
      {
        double b = exec.stack.PopRelease().num;
        double a = exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewFlt(d(a, b)));
        return null;
      };
    }

    if(m.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(string))
    {
      var d = (Action<string>)m.CreateDelegate(typeof(Action<string>));
      return (VM.ExecState exec, FuncArgsInfo _) =>
      {
        d(exec.stack.PopRelease().str);
        return null;
      };
    }

    return Generic(m, ps);
  }

  //shortcut: boxes through Invoke, which is what makes generating the shim worth it - every
  //          shape here would be specialised source instead
  static FuncSymbolNative.Cb Generic(MethodInfo m, ParameterInfo[] ps)
  {
    return (VM.ExecState exec, FuncArgsInfo _) =>
    {
      var vals = new object[ps.Length];
      for(int i = ps.Length; i-- > 0;)
      {
        var v = exec.stack.PopRelease();
        var t = ps[i].ParameterType;
        if(t == typeof(long)) vals[i] = (long)v.num;
        else if(t == typeof(double)) vals[i] = v.num;
        else if(t == typeof(bool)) vals[i] = v.bval;
        else vals[i] = v.str;
      }

      var res = m.Invoke(null, vals);

      if(m.ReturnType == typeof(long)) exec.stack.Push(Val.NewInt((long)res));
      else if(m.ReturnType == typeof(double)) exec.stack.Push(Val.NewFlt((double)res));
      else if(m.ReturnType == typeof(bool)) exec.stack.Push(Val.NewBool((bool)res));
      else if(m.ReturnType == typeof(string)) exec.stack.Push(Val.NewStr((string)res));

      return null;
    };
  }
}

}
