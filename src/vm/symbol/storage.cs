using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl
{

public class SymbolsStorage : marshall.IMarshallable, IEnumerable<Symbol>
{
  internal IScope scope;

  internal List<Symbol> list = new List<Symbol>();

  //NOTE: used for lookup by name
  Dictionary<string, int> name2idx = new Dictionary<string, int>();

  //NOTE: only names carrying more than one symbol are in here, so an ordinary lookup never
  //      touches it. A func's index into its module is its position in 'list', so overloads
  //      are plain entries at their own indices and the bytecode is none the wiser
  Dictionary<string, List<int>> name2overloads;

  public int Count
  {
    get { return list.Count; }
  }

  public Symbol this[int index]
  {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    get { return list[index]; }
  }

  public SymbolsStorage(IScope scope)
  {
    if(scope == null)
      throw new Exception("Scope is null");
    this.scope = scope;
  }

  public bool Contains(string name)
  {
    return Find(name) != null;
  }

  public Symbol Find(string name)
  {
    int idx;
    if(!name2idx.TryGetValue(name, out idx))
      return null;
    return list[idx];
  }

  public void Add(Symbol s)
  {
    var prev = Find(s.name);
    if(prev != null && !CanOverload(s))
      throw new SymbolError(s, "already defined symbol '" + s.name + "'");

    //only assingning scope if it's not assigned yet
    if(s.scope == null)
      s.scope = scope;

    if(s is IScopeIndexed si && si.scope_idx == -1)
      si.scope_idx = list.Count;

    list.Add(s);

    if(prev == null)
      name2idx.Add(s.name, list.Count - 1);
    else
      AddOverload(s.name, list.Count - 1);
  }

  //NOTE: natives in a namespace or a class for now - a script func still owns its name
  //      outright, and an interface resolves a member by name alone. A signature already taken
  //      is still a redefinition, whatever it is declared next to
  public bool CanOverload(Symbol next)
  {
    if(!(scope is Namespace) && !(scope is ClassSymbol))
      return false;

    if(!(next is FuncSymbolNative nf))
      return false;

    foreach(var other in FindAll(next.name))
    {
      if(!(other is FuncSymbolNative of) || SameSignature(of, nf))
        return false;

      //NOTE: an override looks its base up by name, so a name carrying several signatures
      //      would hand it whichever came first
      if(of.attribs.HasFlag(FuncAttrib.Virtual) || of.attribs.HasFlag(FuncAttrib.Override))
        return false;
    }

    if(nf.attribs.HasFlag(FuncAttrib.Virtual) || nf.attribs.HasFlag(FuncAttrib.Override))
      return false;

    return true;
  }

  public static bool SameSignature(FuncSymbol a, FuncSymbol b)
  {
    if(a.GetTotalArgsNum() != b.GetTotalArgsNum())
      return false;

    for(int i = 0; i < a.GetTotalArgsNum(); ++i)
    {
      if(a.TryGetArg(i)?.type.Get() != b.TryGetArg(i)?.type.Get())
        return false;
    }
    return true;
  }

  void AddOverload(string name, int idx)
  {
    if(name2overloads == null)
      name2overloads = new Dictionary<string, List<int>>();

    List<int> all;
    if(!name2overloads.TryGetValue(name, out all))
    {
      all = new List<int>();
      all.Add(name2idx[name]);
      name2overloads.Add(name, all);
    }
    all.Add(idx);
  }

  //NOTE: every symbol under this name, the only one when it isn't overloaded
  public List<Symbol> FindAll(string name)
  {
    var res = new List<Symbol>();

    List<int> all;
    if(name2overloads != null && name2overloads.TryGetValue(name, out all))
    {
      for(int i = 0; i < all.Count; ++i)
        res.Add(list[all[i]]);
    }
    else
    {
      var one = Find(name);
      if(one != null)
        res.Add(one);
    }

    return res;
  }

  public void RemoveAt(int index)
  {
    var s = list[index];
    if(s.scope == scope)
      s.scope = null;
    list.RemoveAt(index);
    name2idx.Remove(s.name);
    name2overloads?.Remove(s.name);
  }

  public Symbol TryAt(int index)
  {
    if(index < 0 || index >= list.Count)
      return null;
    return list[index];
  }

  public int IndexOf(Symbol s)
  {
    //TODO: use lookup by name instead?
    return list.IndexOf(s);
  }

  public int IndexOf(string name)
  {
    int idx;
    if(!name2idx.TryGetValue(name, out idx))
      return -1;
    return idx;
  }

  public bool Replace(Symbol what, Symbol subst)
  {
    int idx = IndexOf(what);
    if(idx == -1)
      return false;

    list[idx] = subst;

    name2idx.Remove(what.name);
    name2idx[subst.name] = idx;

    return true;
  }

  public void Clear()
  {
    foreach(var s in list)
    {
      if(s.scope == scope)
        s.scope = null;
    }

    list.Clear();
    name2idx.Clear();
    name2overloads = null;
  }

  public void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.SyncGeneric(ctx, list);

    if(ctx.is_read)
    {
      for(int idx = 0; idx < list.Count; ++idx)
      {
        var tmp = list[idx];
        tmp.scope = scope;
        if(name2idx.ContainsKey(tmp.name))
          AddOverload(tmp.name, idx);
        else
          name2idx.Add(tmp.name, idx);
      }
    }
  }

  public void UnionWith(SymbolsStorage o)
  {
    for(int i = 0; i < o.Count; ++i)
      Add(o[i]);
  }

  public IEnumerator<Symbol> GetEnumerator()
  {
    return list.GetEnumerator();
  }

  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

}