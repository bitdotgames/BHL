using System.Collections.Generic;
using System.Text;

namespace bhl
{

public partial class VM : INamedResolver
{
#if !BHL_TRACK_LEAKS
  //NOTE: both do nothing unless built with BHL_TRACK_LEAKS
  public void TrackLeaks() {}
  public string DumpLeaks(int max_items = 50) { return ""; }
#else
  //NOTE: off by default since it keeps every pooled object referenced: otherwise a leaked
  //      cycle is collected by .NET, it's only the pool that never gets it back
  public void TrackLeaks()
  {
    vrefs_pool.tracked = new List<ValRef>();
    vlsts_pool.tracked = new List<ValList>();
    vmaps_pool.tracked = new List<ValMap>();
    fptrs_pool.tracked = new List<FuncPtr>();
  }

  struct LeakRef
  {
    public IRefcounted from;
    public IRefcounted to;
    //an index in a list or a class, -1 if there's none
    public int idx;
  }

  static void AddLive<T>(Pool<T> pool, List<IRefcounted> live) where T : class
  {
    if(pool.tracked == null)
      return;
    foreach(var o in pool.tracked)
    {
      var rc = (IRefcounted)o;
      if(rc.refs > 0)
        live.Add(rc);
    }
  }

  //NOTE: what is still referenced, who holds it and the cycles it makes. Empty if there's
  //      nothing or if TrackLeaks() wasn't called before the objects were created
  public string DumpLeaks(int max_items = 50)
  {
    var live = new List<IRefcounted>();
    AddLive(vlsts_pool, live);
    AddLive(vmaps_pool, live);
    AddLive(vrefs_pool, live);
    AddLive(fptrs_pool, live);
    if(live.Count == 0)
      return "";

    var index = new Dictionary<IRefcounted, int>();
    for(int i = 0; i < live.Count; ++i)
      index[live[i]] = i;

    var obj_types = new Dictionary<IRefcounted, IType>();
    var refs = new List<LeakRef>();

    void Ref(IRefcounted from, in Val v, int idx)
    {
      if(v._refc == null || !index.ContainsKey(v._refc))
        return;
      refs.Add(new LeakRef { from = from, to = v._refc, idx = idx });
      if(v.type != null && !obj_types.ContainsKey(v._refc))
        obj_types[v._refc] = v.type;
    }

    foreach(var o in live)
    {
      if(o is ValList lst)
      {
        for(int i = 0; i < lst.Count; ++i)
          Ref(o, lst[i], i);
      }
      else if(o is ValMap map)
      {
        foreach(var kv in map)
        {
          Ref(o, kv.Key, -1);
          Ref(o, kv.Value, -1);
        }
      }
      else if(o is ValRef vr)
        Ref(o, vr.val, -1);
      else if(o is FuncPtr ptr)
      {
        for(int i = 0; i < ptr.upvals.Count; ++i)
          Ref(o, ptr.upvals.Values[i].val, -1);
      }
    }

    string Name(IRefcounted o)
    {
      if(o is FuncPtr ptr)
        return "func ptr " + (ptr.native != null
          ? ptr.native.name
          : ptr.module?.name + ":" + ptr.module?.decl.compiled.ip2src_line.TryMap(ptr.func_ip));
      if(obj_types.TryGetValue(o, out var type))
        return type.GetName();
      return o is ValList ? "list" : o is ValMap ? "map" : "ref";
    }

    string Via(in LeakRef r)
    {
      if(r.from is FuncPtr)
        return " (captured)";
      if(r.idx == -1)
        return "";
      if(obj_types.TryGetValue(r.from, out var type) && type is ClassSymbolScript cs &&
         cs._all_members != null && r.idx < cs._all_members.Length)
        return "." + cs._all_members[r.idx].name;
      return "[" + r.idx + "]";
    }

    var sb = new StringBuilder();
    sb.Append("Leaked objects: ").Append(live.Count).Append('\n');
    for(int i = 0; i < live.Count && i < max_items; ++i)
    {
      sb.Append("  ").Append(Name(live[i])).Append(" (refs ").Append(live[i].refs).Append(") held by: ");
      bool any = false;
      foreach(var r in refs)
      {
        if(r.to != live[i])
          continue;
        sb.Append(any ? ", " : "").Append(Name(r.from)).Append(Via(r));
        any = true;
      }
      if(!any)
        sb.Append("something else (a global, a fiber or native code)");
      sb.Append('\n');
    }
    if(live.Count > max_items)
      sb.Append("  ...\n");

    //NOTE: a cycle is reported from its first object, the search never goes below it
    int cycles = 0;
    var path = new List<LeakRef>();
    var on_path = new HashSet<IRefcounted>();

    void Search(int start, IRefcounted at)
    {
      foreach(var r in refs)
      {
        if(r.from != at || cycles >= max_items)
          continue;
        if(r.to == live[start])
        {
          path.Add(r);
          sb.Append("Cycle: ");
          foreach(var step in path)
            sb.Append(Name(step.from)).Append(Via(step)).Append(" -> ");
          sb.Append(Name(live[start])).Append('\n');
          path.RemoveAt(path.Count - 1);
          ++cycles;
        }
        else if(index[r.to] > start && on_path.Add(r.to))
        {
          path.Add(r);
          Search(start, r.to);
          path.RemoveAt(path.Count - 1);
          on_path.Remove(r.to);
        }
      }
    }

    for(int i = 0; i < live.Count; ++i)
      Search(i, live[i]);

    return sb.ToString();
  }
#endif
}

}
