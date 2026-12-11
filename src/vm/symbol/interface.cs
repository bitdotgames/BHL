using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;

namespace bhl
{

public abstract class InterfaceSymbol : Symbol, IInstantiable, IEnumerable<Symbol>
{
  static int _type_id_counter = -1;

  //unique runtime ID used for O(1) itable lookup
  public readonly int type_id;

  internal SymbolsStorage members;

  public TypeSet<InterfaceSymbol> inherits = new TypeSet<InterfaceSymbol>();

  HashSet<IInstantiable> related_types;

  public InterfaceSymbol(Origin origin, string name)
    : base(origin, name)
  {
    type_id = Interlocked.Increment(ref _type_id_counter);
    this.members = new SymbolsStorage(this);
  }

  //marshall factory version
  public InterfaceSymbol()
    : this(null, null)
  {
  }

  public void Define(Symbol sym)
  {
    if(!(sym is FuncSymbol))
      throw new Exception("Only function symbols supported, given " + sym?.GetType().Name);

    members.Add(sym);
  }

  //NOTE: every symbol under this name, this interface's own ahead of the ones it inherits
  public List<Symbol> ResolveAll(string name)
  {
    var res = members.FindAll(name);

    for(int i = 0; i < inherits.Count; ++i)
      res.AddRange(inherits[i].ResolveAll(name));

    return res;
  }

  public Symbol Resolve(string name)
  {
    var sym =  members.Find(name);
    if(sym != null)
      return sym;

    for(int i = 0; i < inherits.Count; ++i)
    {
      var tmp = inherits[i].Resolve(name);
      if(tmp != null)
        return tmp;
    }

    return null;
  }

  public IScope GetFallbackScope()
  {
    return scope;
  }

  public IEnumerator<Symbol> GetEnumerator()
  {
    return members.GetEnumerator();
  }

  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

  public void SetInherits(IList<InterfaceSymbol> inherits)
  {
    if(inherits == null)
      return;

    foreach(var ext in inherits)
      this.inherits.Add(ext);
  }

  public FuncSymbol FindMethod(string name)
  {
    return Resolve(name) as FuncSymbol;
  }

  public HashSet<IInstantiable> GetAllRelatedTypesSet()
  {
    if(related_types == null)
    {
      related_types = new HashSet<IInstantiable>();
      related_types.Add(this);
      for(int i = 0; i < inherits.Count; ++i)
      {
        var ext = (IInstantiable)inherits[i];
        if(!related_types.Contains(ext))
          related_types.UnionWith(ext.GetAllRelatedTypesSet());
      }
    }

    return related_types;
  }
}

public class InterfaceSymbolScript : InterfaceSymbol
{
  public const uint CLASS_ID = 18;

  public InterfaceSymbolScript(Origin origin, string name)
    : base(origin, name)
  {
  }

  //marshall factory version
  public InterfaceSymbolScript()
    : this(null, null)
  {
  }

  //NOTE: convenience for declaring a method's signature directly from C# (e.g. bindings
  //      declaring an interface that userland BHL classes then implement normally, dispatched
  //      through the same itable/CallMethodIface path as any interface parsed from .bhl source)
  public FuncSymbolScript DefineMethod(string name, ProxyType ret_type, params FuncArgSymbol[] args)
  {
    return DefineMethod(name, ret_type, is_coro: false, args);
  }

  public FuncSymbolScript DefineMethod(string name, ProxyType ret_type, bool is_coro, params FuncArgSymbol[] args)
  {
    var fs = new FuncSymbolScript(origin, name, is_coro ? FuncAttrib.Coro : FuncAttrib.None, ret_type, args);
    Define(fs);
    return fs;
  }

  public override uint ClassId()
  {
    return CLASS_ID;
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
    refs.Index(inherits);
    refs.Index(members.list);
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref name);
    marshall.Marshall.Sync(ctx, ref inherits);
    marshall.Marshall.Sync(ctx, ref members);
    marshall.Marshall.Sync(ctx, ref attrs);
  }
}

public class InterfaceSymbolNative : InterfaceSymbol, INativeType
{
  IList<ProxyType> proxy_inherits;
  FuncSymbol[] funcs;
  System.Type native_type;

  public InterfaceSymbolNative(
    Origin origin,
    string name,
    IList<ProxyType> proxy_inherits,
    params FuncSymbol[] funcs
  )
    : base(origin, name)
  {
    this.proxy_inherits = proxy_inherits;
    this.funcs = funcs;
  }

  public InterfaceSymbolNative(
    Origin origin,
    string name,
    IList<ProxyType> proxy_inherits,
    System.Type native_type,
    params FuncSymbol[] funcs
  )
    : this(origin, name, proxy_inherits, funcs)
  {
    this.native_type = native_type;
  }

  public System.Type GetNativeType()
  {
    return native_type;
  }

  public object GetNativeObject(Val v)
  {
    return v.obj;
  }

  public void Setup()
  {
    List<InterfaceSymbol> inherits = null;
    if(proxy_inherits != null && proxy_inherits.Count > 0)
    {
      inherits = new List<InterfaceSymbol>();
      foreach(var pi in proxy_inherits)
      {
        var iface = pi.Get() as InterfaceSymbol;
        if(iface == null)
          throw new Exception("Inherited interface not found" + pi);

        inherits.Add(iface);
      }

      SetInherits(inherits);
    }

    foreach(var func in funcs)
      Define(func);
  }

  public override uint ClassId()
  {
    throw new NotImplementedException();
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
    if(proxy_inherits != null)
      refs.Index(proxy_inherits);
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    throw new NotImplementedException();
  }
}

}
