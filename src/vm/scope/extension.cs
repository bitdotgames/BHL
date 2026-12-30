using System;
using System.Collections.Generic;

namespace bhl
{

public static class ScopeExtensions
{
  public struct Scope2Resolver : INamedResolver
  {
    IScope scope;

    public Scope2Resolver(IScope scope)
    {
      this.scope = scope;
    }

    public INamed ResolveNamedByPath(NamePath path)
    {
      return scope.ResolveSymbolByPath(path);
    }
  }

  public static bool TryDefine(this IScope scope, Symbol symb, out SymbolError error)
  {
    error = null;

    try
    {
      scope.Define(symb);
    }
    catch(SymbolError err)
    {
      error = err;
      return false;
    }

    return true;
  }

  public static Scope2Resolver R(this IScope scope)
  {
    return new Scope2Resolver(scope);
  }

  public static T Resolve<T>(this IScope scope, string name) where T : Symbol
  {
    return scope.Resolve(name) as T;
  }

  public static NamePath GetFullTypePath(this Symbol sym)
  {
    if(sym == null)
      return "?";
    return sym.scope.GetFullTypePath(sym.name);
  }

  public static NamePath GetFullTypePath(this IType type)
  {
    if(type == null)
      return "?";
    else if(type is Symbol s)
      return s.GetFullTypePath();
    else
      return type.ToString();
  }

  public static NamePath GetFullTypePath(this IScope scope, string name)
  {
    if(name == null)
      return "?";

    //TODO: this looks a bit like a hack but it's needed for some types (e.g arrays) which names are fully specified
    if(name.IndexOf('.') != -1)
      return name;

    var path = new NamePath(name);

    while(scope != null)
    {
      if(scope is Namespace ns)
      {
        if(ns.name.Length == 0)
          break;

        path.Add(ns.name);
        scope = ns.scope;
      }
      else if(scope is ClassSymbol cl)
      {
        path.Add(cl.name);
        scope = cl.scope;
      }
      else if(scope is InterfaceSymbol ifs)
      {
        path.Add(ifs.name);
        scope = ifs.scope;
      }
      else
        scope = scope.GetFallbackScope();
    }

    //let's reverse path
    if(path.Count > 1)
    {
      for(int i = 0; i < (path.Count / 2); ++i)
        (path[i], path[path.Count - i - 1]) = (path[path.Count - i - 1], path[i]);
    }

    return path;
  }

  public static IScope GetRootScope(this Symbol sym)
  {
    return sym.scope?.GetRootScope();
  }

  public static IScope GetRootScope(this IScope scope)
  {
    IScope tmp;
    while((tmp = scope.GetFallbackScope()) != null)
      scope = tmp;
    return scope;
  }

  public static Namespace GetNamespace(this IScope scope)
  {
    var tmp = scope;
    do
    {
      if(tmp is Namespace ns)
        return ns;
      tmp = tmp.GetFallbackScope();
    } while(tmp != null);

    return null;
  }

  public static Namespace GetRootNamespace(this IScope scope)
  {
    return scope.GetRootScope() as Namespace;
  }

  public static ModuleDeclared GetModule(this IScope scope)
  {
    return scope.GetNamespace()?.module;
  }

  //NOTE: the first item of the resolved path is tried to be resolved
  //      with fallback (e.g. trying the 'upper' scopes)
  public static Symbol ResolveSymbolByPath(this IScope scope, NamePath path)
  {
    for(int i = 0; i < path.Count; ++i)
    {
      //NOTE: for the root item let's resolve with fallback
      var symb = i == 0 ? scope.ResolveWithFallback(path[i]) : scope.ResolveRelatedOnly(path[i]);

      //let's check if it's the last path item
      if(i == path.Count - 1)
        return symb;

      scope = symb as IScope;
      //we can't proceed 'deeper' if the last resolved
      //symbol is not a scope
      if(scope == null)
        return null;
    }

    return null;
  }

  //NOTE: every symbol the path names, which is one unless the last item is an overloaded func.
  //      The walk down to the owning scope is the same as ResolveSymbolByPath's
  public static void ResolveSymbolsByPath(this IScope scope, NamePath path, List<Symbol> result)
  {
    for(int i = 0; i < path.Count - 1; ++i)
    {
      var step = i == 0 ? scope.ResolveWithFallback(path[i]) : scope.ResolveRelatedOnly(path[i]);

      scope = step as IScope;
      if(scope == null)
        return;
    }

    string last = path[path.Count - 1];

    if(scope is Namespace ns)
      result.AddRange(ns.ResolveAll(last));
    else if(scope is ClassSymbol cs)
      result.AddRange(cs.ResolveAll(last));
    else if(scope is InterfaceSymbol ifs)
      result.AddRange(ifs.ResolveAll(last));
    else
    {
      var one = path.Count == 1 ? scope.ResolveWithFallback(last) : scope.ResolveRelatedOnly(last);
      if(one != null)
        result.Add(one);
    }
  }

  public static Symbol ResolveWithFallback(this IScope scope, string name, int level = 0)
  {
    var s = scope.Resolve(name);

    if(s == null)
    {
      var fallback = scope.GetFallbackScope();
      if(fallback != null)
        s = fallback.ResolveWithFallback(name, level + 1);
    }

    if(s != null)
    {
      //NOTE: in case the symbol is local to module we should
      //      return it only if we actually own it
      bool check_local = level == 0 && s.IsModuleLocal();
      if(!check_local || (check_local && s.scope.GetModule() == scope.GetModule()))
        return s;
    }

    return null;
  }

  public static bool IsModuleLocal(this Symbol symb)
  {
    if(symb is FuncSymbol fs && fs.attribs.HasFlag(FuncAttrib.Static) && fs.scope is Namespace)
      return true;
    else if(symb is GlobalVariableSymbol gs && gs.is_module_local)
      return true;

    return false;
  }

  public static Symbol ResolveRelatedOnly(this IScope scope, string name)
  {
    if(scope is IInstantiable iitype)
    {
      var type_set = iitype.GetAllRelatedTypesSet();
      foreach(var item in type_set)
      {
        var s = item.Resolve(name);
        if(s != null)
          return s;
      }

      return null;
    }
    else
      return scope.Resolve(name);
  }

  public static FuncSymbolScript FindEnclosingFuncSymbol(this IScope scope)
  {
    var fallback = scope;
    while(fallback != null)
    {
      if(fallback is FuncSymbolScript fss)
        return fss;
      fallback = fallback.GetFallbackScope();
    }

    return null;
  }

  public static string DumpMembers(this IScope scope, int level = 0)
  {
    string str = new String(' ', level) + (scope is INamed named ? named.GetName() + " : " : "") + scope.GetType().Name;

    if(scope is FuncSymbol)
      str += "(";
    else
      str += " {\n";

    if(scope is IEnumerable<Symbol> ies)
    {
      foreach(var m in ies)
      {
        if(scope is FuncSymbol)
          str += m.name + " : " + ((ITyped)m).GetIType().GetName() + ", ";
        else if(m is IScope s)
          str += s.DumpMembers(level + 1) + "\n";
        else if(m is ITyped typed)
          str += new String(' ', level + 1) + m.name + " : " + typed.GetIType()?.GetName() + "(" + m.GetType().Name +
                 ")\n";
        else
          str += new String(' ', level + 1) + m.name + " : " + m.GetType().Name + "\n";
      }
    }

    if(scope is FuncSymbol)
      str += ")";
    else
      str += new String(' ', level) + "}";
    return str;
  }

  //NOTE: declared_only - a class gives the members it declares, without the inherited ones
  public static void ForAllSymbols(this IScope scope, System.Action<Symbol> cb, bool declared_only = false)
  {
    var ies = declared_only && scope is ClassSymbol cs ? cs.members : scope as IEnumerable<Symbol>;
    if(ies == null)
      return;

    foreach(var m in ies)
    {
      cb(m);
      if(m is IScope s)
        s.ForAllSymbols(cb, declared_only);
    }
  }

  public struct TypeArg
  {
    public string name;
    public ProxyType tp;

    public static implicit operator TypeArg(string name)
    {
      return new TypeArg(name);
    }

    public static implicit operator TypeArg(ProxyType tp)
    {
      return new TypeArg(tp);
    }

    public static implicit operator TypeArg(IntSymbol s)
    {
      return new TypeArg(s);
    }

    public static implicit operator TypeArg(BoolSymbol s)
    {
      return new TypeArg(s);
    }

    public static implicit operator TypeArg(StringSymbol s)
    {
      return new TypeArg(s);
    }

    public static implicit operator TypeArg(FloatSymbol s)
    {
      return new TypeArg(s);
    }

    public static implicit operator TypeArg(VoidSymbol s)
    {
      return new TypeArg(s);
    }

    public static implicit operator TypeArg(ClassSymbolNative s)
    {
      return new TypeArg(s);
    }

    public TypeArg(string name)
    {
      this.name = name;
      this.tp = null;
    }

    public TypeArg(ProxyType tp)
    {
      this.name = null;
      this.tp = tp;
    }
  }

  public static ProxyType T(this INamedResolver self, IType t)
  {
    if(self is IProxyTypeCache cache)
      return cache.InternProxyType(t);
    return new ProxyType(t);
  }

  public static ProxyType T(this INamedResolver self, string name)
  {
    if(self is IProxyTypeCache cache)
      return cache.InternProxyType(name);
    return new ProxyType(self, name);
  }

  public static ProxyType T(this INamedResolver self, TypeArg tn)
  {
    if(tn.tp != null)
      return tn.tp;
    else
      return self.T(tn.name);
  }

  public static ProxyType TRef(this INamedResolver self, TypeArg tn)
  {
    return self.T(new RefType(self.T(tn)));
  }

  public static ProxyType TArr(this INamedResolver self, TypeArg tn)
  {
    var item_type = self.T(tn);

    ProxyType Make()
    {
      var arr_type = new GenericArrayTypeSymbol(new Origin(), item_type);
      arr_type.Setup();
      return self.T(arr_type);
    }

    if(self is IProxyTypeCache cache && !item_type.HasTypeParams)
      return cache.InternProxyType("[]" + item_type, _ => Make());
    return Make();
  }

  public static ProxyType TMap(this INamedResolver self, TypeArg kt, TypeArg vt)
  {
    var key_type = self.T(kt);
    var val_type = self.T(vt);

    ProxyType Make()
    {
      var map_type = new GenericMapTypeSymbol(new Origin(), key_type, val_type);
      map_type.Setup();
      return self.T(map_type);
    }

    if(self is IProxyTypeCache cache && !key_type.HasTypeParams && !val_type.HasTypeParams)
      return cache.InternProxyType("[" + key_type + "]" + val_type, _ => Make());
    return Make();
  }

  public static ProxyType TFunc(this INamedResolver self, bool is_coro, TypeArg ret_type, params TypeArg[] arg_types)
  {
    return self.TFunc(is_coro ? FuncSignatureAttrib.Coro : 0, ret_type, arg_types);
  }

  public static ProxyType TFunc(this INamedResolver self, FuncSignatureAttrib attribs, TypeArg ret_type,
    params TypeArg[] arg_types)
  {
    var ret = self.T(ret_type);
    var args = new ProxyType[arg_types.Length];
    for(int i = 0; i < arg_types.Length; ++i)
      args[i] = self.T(arg_types[i]);

    ProxyType Make()
    {
      var sig = new FuncSignature(attribs, ret);
      foreach(var arg in args)
        sig.AddArg(arg);
      return self.T(sig);
    }

    if(self is IProxyTypeCache cache && !ret.HasTypeParams && !Array.Exists(args, a => a.HasTypeParams))
      return cache.InternProxyType(
        "func#" + (int)attribs + " " + ret + "(" + string.Join(",", (object[])args) + ")",
        _ => Make()
      );
    return Make();
  }

  public static ProxyType TFunc(this INamedResolver self, TypeArg ret_type, params TypeArg[] arg_types)
  {
    return self.TFunc(false, ret_type, arg_types);
  }

  //convinience alias for TTuple
  public static ProxyType T(this INamedResolver self, params TypeArg[] types)
  {
    return self.TTuple(types);
  }

  public static ProxyType TTuple(this INamedResolver self, params TypeArg[] type_args)
  {
    var items = new ProxyType[type_args.Length];
    for(int i = 0; i < type_args.Length; ++i)
      items[i] = self.T(type_args[i]);

    ProxyType Make()
    {
      var tuple = new TupleType();
      foreach(var item in items)
        tuple.Add(item);
      return self.T(tuple);
    }

    if(self is IProxyTypeCache cache && !Array.Exists(items, i => i.HasTypeParams))
      return cache.InternProxyType("tuple#" + string.Join(",", (object[])items), _ => Make());
    return Make();
  }
}

}
