using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace bhl
{

public partial class VM : INamedResolver
{
  public Types types;

  public VMDebugger debugger;

  public struct FuncAddr
  {
    public Module module;

    public FuncSymbolScript fs;
    public int ip;

    public FuncSymbolNative fsn;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator FuncAddr(FuncSymbolScript fss)
    {
      return new FuncAddr(fss);
    }

    public bool is_native
    {
      get { return fsn != null; }
    }

    FuncSymbol _symbol;

    public FuncSymbol symbol
    {
      get
      {
        if(_symbol == null)
          _symbol = FindSymbol();
        return _symbol;
      }
    }

    //TODO: add ctor for FuncSymbolNative?
    public FuncAddr(FuncSymbolScript fss)
    {
      module = null;
      fs = fss;
      ip = fss._ip_addr;
      fsn = null;
      _symbol = fs;
    }

    FuncSymbol FindSymbol()
    {
      if(fs != null)
        return fs;
      else if(fsn != null)
        return fsn;
      else if(module != null)
        return module.decl.TryMapIp2Func(ip);

      return null;
    }
  }

  public struct VarAddr
  {
    public Module module;
    public VariableSymbol vs;
    public ValRef val_ref;
  }

  public struct SymbolSpec : IEquatable<SymbolSpec>
  {
    public string module;
    public NamePath path;

    public SymbolSpec(string module, NamePath path)
    {
      this.module = module;
      this.path = path;
    }

    public bool Equals(SymbolSpec other)
    {
      return module == other.module && path.Equals(other.path);
    }

    public override bool Equals(object obj)
    {
      return obj is SymbolSpec other && Equals(other);
    }

    public override int GetHashCode()
    {
      return HashCode.Combine(module, path);
    }

    public override string ToString()
    {
      return path + "(" + module + ")";
    }
  }

  public VM(Types types = null, IModuleLoader loader = null)
  {
    if(types == null)
      types = new Types();
    this.types = types;
    this.loader = loader;

    foreach(var kv in types.modules)
    {
      var m = new Module(kv.Value);
      m.Setup(types, null);
      RegisterModule(m);
    }
  }

  //NOTE: the runtime-only counterpart to CompilationExecutor.CompileAndLoadVM: 'types' carries
  //      the native bindings the bundle was compiled against, registered by the host
  public static VM FromBytecode(Stream bytecode, Types types = null, bool strict_natives = false)
  {
    types ??= new Types();
    var loader = new ModuleLoader(types, bytecode, strict_natives);
    return new VM(types, loader);
  }

  public bool TryFindFuncAddr(NamePath path, out FuncAddr addr)
  {
    addr = default(FuncAddr);

    var fs = ResolveNamedByPath(path) as FuncSymbol;
    if(fs == null)
      return false;

    addr = MakeFuncAddr(fs);
    return true;
  }

  //NOTE: a name may carry several signatures and this one resolves by name alone, so it hands
  //      back every func under it - the caller picks by signature. 'addrs' is appended to
  public bool TryFindFuncAddrs(NamePath path, List<FuncAddr> addrs)
  {
    var found = new List<Symbol>();

    foreach(var kv in modules)
    {
      kv.Value.ns.ResolveSymbolsByPath(path, found);
      if(found.Count > 0)
        break;
    }

    int before = addrs.Count;
    for(int i = 0; i < found.Count; ++i)
    {
      if(found[i] is FuncSymbol fs)
        addrs.Add(MakeFuncAddr(fs));
    }

    return addrs.Count > before;
  }

  FuncAddr MakeFuncAddr(FuncSymbol fs)
  {
    var fss = fs as FuncSymbolScript;
    modules.TryGetValue(((Namespace)fs.scope).module, out var module);

    return new FuncAddr()
    {
      module = module,
      fs = fss,
      ip = fss?._ip_addr ?? -1,
      fsn = fss != null ? null : fs as FuncSymbolNative,
    };
  }

  public bool TryFindVarAddr(NamePath path, out VarAddr addr)
  {
    addr = default(VarAddr);

    var vs = ResolveNamedByPath(path) as VariableSymbol;
    if(vs == null)
      return false;

    var cm = modules[((Namespace)vs.scope).module];

    addr = new VarAddr()
    {
      module = cm,
      vs = vs,
      val_ref = (ValRef)cm.gvars.vals[vs.scope_idx]._refc
    };

    return true;
  }

  public INamed ResolveNamedByPath(NamePath path)
  {
    foreach(var kv in modules)
    {
      var s = kv.Value.ns.ResolveSymbolByPath(path);
      if(s != null)
        return s;
    }

    return null;
  }

  public void Stop()
  {
    for(int i = fibers.Count; i-- > 0;)
    {
      var fiber = fibers[i];
      fiber.Stop();
      fiber.Release();
      fibers.RemoveAt(i);
    }
  }

  public void GetStackTrace(Dictionary<ExecState, List<TraceItem>> info)
  {
    for(int i = 0; i < fibers.Count; ++i)
    {
      var fb = fibers[i];
      var trace = new List<TraceItem>();
      fb.GetStackTrace(trace);
      info[fb.exec] = trace;
    }

    for(int i = 0; i <= script_executor_idx; ++i)
    {
      var exec = script_executors[i];
      var trace = new List<TraceItem>();
      exec.GetStackTrace(trace);
      info[exec] = trace;
    }
  }

  public bool Tick()
  {
    return Tick(fibers, ref last_fiber);
  }

  //NOTE: this version assumes that stopped fibers are released and removed
  //returns true if still has running fibers
  static public bool Tick(List<Fiber> fibers, ref Fiber last_fiber)
  {
    int alive = 0;
    int i = 0;
    try
    {
      for(; i < fibers.Count; ++i)
      {
        var fiber = fibers[i];
        last_fiber = fiber;
        fiber.Tick();
        if(fiber.IsStopped())
          fiber.Release();
        else
          fibers[alive++] = fiber;
      }
    }
    finally
    {
      //NOTE: only if a fiber has thrown: it's released on the next tick, the ones after it are ticked then
      for(; i < fibers.Count; ++i)
        fibers[alive++] = fibers[i];
      fibers.RemoveRange(alive, fibers.Count - alive);
    }

    return fibers.Count != 0;
  }
}

}
