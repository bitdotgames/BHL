using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace bhl
{

public class LocalVarTable
{
  struct Slot : marshall.IMarshallable
  {
    public int idx;
    public string name;

    public void Sync(marshall.SyncContext ctx)
    {
      marshall.Marshall.Sync(ctx, ref idx);
      marshall.Marshall.Sync(ctx, ref name);
    }
  }

  class Func : marshall.IMarshallable
  {
    public int ip;
    public List<Slot> slots = new List<Slot>();

    public void Sync(marshall.SyncContext ctx)
    {
      marshall.Marshall.Sync(ctx, ref ip);
      marshall.Marshall.Sync(ctx, slots);
    }
  }

  //NOTE: kept the way it's stored. Lookups scan it: only a debugger does them
  List<Func> funcs = new List<Func>();

  Func Find(int func_ip)
  {
    //the function being compiled is the last one
    for(int i = funcs.Count; i-- > 0;)
    {
      if(funcs[i].ip == func_ip)
        return funcs[i];
    }
    return null;
  }

  public void Add(int func_ip, int slot_idx, string name)
  {
    var func = Find(func_ip);
    if(func == null)
      funcs.Add(func = new Func { ip = func_ip });

    var slot = new Slot { idx = slot_idx, name = name };
    for(int i = 0; i < func.slots.Count; ++i)
    {
      if(func.slots[i].idx == slot_idx)
      {
        func.slots[i] = slot;
        return;
      }
    }
    func.slots.Add(slot);
  }

  public string TryGet(int func_ip, int slot_idx)
  {
    var func = Find(func_ip);
    if(func != null)
    {
      foreach(var slot in func.slots)
        if(slot.idx == slot_idx)
          return slot.name;
    }
    return null;
  }

  public int TryGetSlot(int func_ip, string name)
  {
    var func = Find(func_ip);
    if(func != null)
    {
      foreach(var slot in func.slots)
        if(slot.name == name)
          return slot.idx;
    }
    return -1;
  }

  //NOTE: null and an empty one are the same thing
  public static void Sync(marshall.SyncContext ctx, ref LocalVarTable v)
  {
    var funcs = v?.funcs;
    marshall.Marshall.Sync(ctx, ref funcs);
    if(ctx.is_read)
      v = funcs == null ? null : new LocalVarTable { funcs = funcs };
  }
}

public class Ip2SrcLine
{
  public List<int> ips = new List<int>();
  public List<int> lines = new List<int>();

  public void Add(int ip, int line)
  {
    ips.Add(ip);
    lines.Add(line);
  }

  public int TryMap(int ip)
  {
    int idx = Search(ip, 0, ips.Count - 1);
    if(idx == -1)
      return 0;
    return lines[idx];
  }

  int Search(int ip, int l, int r)
  {
    if(r >= l)
    {
      int mid = l + (r - l) / 2;

      //checking for IP range
      if(ip <= ips[mid] && (mid == 0 || ip > ips[mid - 1]))
        return mid;

      if(ips[mid] > ip)
        return Search(ip, l, mid - 1);
      else
        return Search(ip, mid + 1, r);
    }

    return -1;
  }

  public void EnsureCapacity(int capacity)
  {
    ips.Capacity = capacity;
    lines.Capacity = capacity;
  }

  // ip2src_line stores the LAST byte of each instruction (to support TryMap's range search).
  // Breakpoints however must be set at the FIRST byte (the opcode), which is what exec.ip
  // holds when the dispatch hook fires. The first byte of instruction i is ips[i-1]+1 for i>0,
  // or 0 for i=0.
  public int FindIpForLine(int line)
  {
    for(int i = 0; i < lines.Count; i++)
      if(lines[i] == line)
        return i == 0 ? 0 : ips[i - 1] + 1;
    return -1;
  }
}

//a native function a module uses
public struct NativeFuncIdx : marshall.IMarshallable
{
  //0 is the global module, an imported one is at (module_idx - 1)
  public int module_idx;
  //in ModuleDeclared.nfunc_index
  public int func_idx;

  public void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref module_idx);
    marshall.Marshall.Sync(ctx, ref func_idx);
  }
}

//a script function of an imported module a module uses
public struct ImportedFuncIdx : marshall.IMarshallable
{
  //in CompiledModule.imports
  public int import_idx;
  //in ModuleDeclared.func_index
  public int func_idx;
  //tells the function if the index is of another version of the module
  public uint hash;

  public void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref import_idx);
    marshall.Marshall.Sync(ctx, ref func_idx);
    marshall.Marshall.Sync(ctx, ref hash);
  }

  //NOTE: numbers of values only: their types may be written differently in a source and in a loaded module
  public static uint GetHash(FuncSymbolScript fs)
  {
    return Hash.CRC32(fs.GetFullTypePath() + " " + fs.signature.arg_types.Count + " " + fs.default_args_num + " " + fs.GetReturnedArgsNum());
  }

  public FuncSymbolScript Find(ModuleDeclared module)
  {
    var index = module.func_index;
    if(func_idx < index.Count && index[func_idx] != null && GetHash(index[func_idx]) == hash)
      return index[func_idx];

    for(int i = 0; i < index.Count; ++i)
      if(index[i] != null && GetHash(index[i]) == hash)
        return index[i];
    return null;
  }
}

public class CompiledModule
{
  public static CompiledModule Empty = new CompiledModule();

  //normalized imported module names
  public List<string> imports;
  public int total_gvars_num;

  public byte[] initcode;
  public GCHandle initcode_handle;
  public byte[] bytecode;
  public GCHandle bytecode_handle;
  public unsafe byte* bytecode_ptr;
  public unsafe byte* initcode_ptr;

  public Const[] constants;
  public TypeRefIndex type_refs;
  public IType[] type_refs_resolved;

  public Ip2SrcLine ip2src_line;
  public LocalVarTable local_var_table;
  public List<NativeFuncIdx> native_funcs = new List<NativeFuncIdx>();
  public List<ImportedFuncIdx> imported_funcs = new List<ImportedFuncIdx>();
  //in ModuleDeclared.func_index
  public int init_func_idx = -1;

  public unsafe CompiledModule(
    int init_func_idx,
    List<string> imports,
    int total_gvars_num,
    Const[] constants,
    TypeRefIndex type_refs,
    byte[] initcode,
    byte[] bytecode,
    Ip2SrcLine ip2src_line)
  {
    this.init_func_idx = init_func_idx;
    this.imports = imports;
    this.total_gvars_num = total_gvars_num;
    this.constants = constants;
    this.type_refs = type_refs;
    this.initcode = initcode;
    this.initcode_handle = GCHandle.Alloc(this.initcode, GCHandleType.Pinned);
    this.initcode_ptr = (byte*)initcode_handle.AddrOfPinnedObject();
    this.bytecode = bytecode;
    this.bytecode_handle = GCHandle.Alloc(this.bytecode, GCHandleType.Pinned);
    this.bytecode_ptr = (byte*)bytecode_handle.AddrOfPinnedObject();
    this.ip2src_line = ip2src_line;
  }

  //NOTE: sentinel ctor for CompiledModule.Empty
  public CompiledModule()
  {
    imports = new List<string>();
    constants = Array.Empty<Const>();
    type_refs = new TypeRefIndex();
    initcode = new byte[0];
    bytecode = new byte[0];
    ip2src_line = new Ip2SrcLine();
    init_func_idx = -1;
  }

  ~CompiledModule()
  {
    if(bytecode_handle.IsAllocated)
      bytecode_handle.Free();
    if(initcode_handle.IsAllocated)
      initcode_handle.Free();
  }

  public void ResolveTypeRefs()
  {
    if(type_refs_resolved == null)
    {
      type_refs_resolved = new IType[type_refs.Count];
      for (int i = 0; i < type_refs.Count; ++i)
        type_refs_resolved[i] = type_refs.all[i].Get();
    }
  }
}

}
