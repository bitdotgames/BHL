using System;
using System.Buffers;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using bhl.marshall;

namespace bhl
{

public class ModuleDeclared : INamedResolver
{
  public int id;

  static int _seq_id = 0;
  internal static int NextId() => Interlocked.Increment(ref _seq_id);

  public string name;
  public string file_path;
  public Namespace ns;

  public FuncNativeModuleIndexer nfunc_index = new FuncNativeModuleIndexer();
  public VarScopeIndexer gvar_index = new VarScopeIndexer();
  public FuncModuleIndexer func_index = new FuncModuleIndexer();

  //TODO: this probably must be more generic since native modules might have imports as well
  public List<string> imports => compiled.imports;
  public int total_gvars_num => compiled.total_gvars_num;

  public int local_gvars_mark = -1;
  public int local_gvars_num => local_gvars_mark == -1 ? gvar_index.Count : local_gvars_mark;

  //non-null for script (compiled) modules once compiled/loaded
  public CompiledModule compiled = CompiledModule.Empty;
  public bool is_native => compiled == CompiledModule.Empty;

  // Set by Phase_SetResult so SetupCachedModules skips this module in future incremental cycles.
  internal bool is_compiled;
  // Set by Setup() so it never runs twice on the same module.
  internal bool is_setup;

  public ModuleDeclared(string name = "", string file_path = "")
  {
    this.name = name;
    this.file_path = file_path;
    this.ns = new Namespace(this, "");
  }

  public ModuleDeclared(ModulePath path)
    : this(path.name, path.file_path)
  {}

  public void InitWithCompiled(CompiledModule compiled)
  {
    this.compiled = compiled;
  }

  public void AssignId()
  {
    if(id == 0)
      id = NextId();
  }

  public void AddImportedGlobalVars(ModuleDeclared imported)
  {
    //NOTE: let's add imported global vars to module's global vars index
    if(local_gvars_mark == -1)
      local_gvars_mark = gvar_index.Count;

    var idx = imported.gvar_index;
    int num = imported.local_gvars_num;

    //NOTE: adding directly without indexing
    for(int i = 0; i < num; ++i)
      gvar_index.index.Add(idx[i]);
  }

  [System.Flags]
  public enum SetupFlags
  {
    All        = 255,
    Imports    = 1,
    Funcs      = 2,
    Gvars      = 4,
    Classes    = 8,
    Namespaces = 16,
  }

  public void Setup(Func<string, ModuleDeclared> import2module)
  {
    lock(this)
    {
      if(is_setup)
        return;
      Setup(import2module, SetupFlags.All);
      is_setup = true;
    }
  }

  internal void Setup(Func<string, ModuleDeclared> import2module, SetupFlags flags)
  {
    if(flags.HasFlag(SetupFlags.Imports))
    {
      foreach(var imp in compiled.imports)
        ns.Link(import2module(imp).ns);
    }

    ns.ForAllLocalSymbols(delegate(Symbol s)
      {
        if(flags.HasFlag(SetupFlags.Funcs) && s is FuncSymbolScript fs)
          SetupFuncSymbol(fs);
        else if(flags.HasFlag(SetupFlags.Funcs) && s is FuncSymbolVirtual fssv &&
                fssv.GetTopOverride() is FuncSymbolScript vsf)
          SetupFuncSymbol(vsf);
        else if(flags.HasFlag(SetupFlags.Gvars) && s is VariableSymbol vs && vs.scope is Namespace)
          gvar_index.index.Add(vs);
        else if(flags.HasFlag(SetupFlags.Classes) && s is ClassSymbol cs)
          cs.Setup();
        else if(flags.HasFlag(SetupFlags.Namespaces) && s is Namespace sns)
          sns.module = this;
      }
    );

    compiled.ResolveTypeRefs();
  }

  public FuncSymbolScript TryMapIp2Func(int ip)
  {
    FuncSymbolScript fsymb = null;
    ns.ForAllLocalSymbols(delegate(Symbol s)
    {
      if(s is FuncSymbolScript ftmp && ftmp._ip_addr == ip)
        fsymb = ftmp;
      else if(s is FuncSymbolVirtual fsv && fsv.GetTopOverride() is FuncSymbolScript fssv && fssv._ip_addr == ip)
        fsymb = fssv;
    });
    return fsymb;
  }

  void SetupFuncSymbol(FuncSymbolScript fss)
  {
    //NOTE: the func symbol might be from another module (e.g in case of class inheritance with the base class
    //      located in a different module). Here we check if module was already set up and if so ignore the symbol
    if(fss._module != null)
      return;

    //interface methods are skipped
    if(fss.scope is InterfaceSymbol)
      return;

    //NOTE: let's ignore not 'our' functions, e.g methods from other base classes located in other modules.
    //      This is especially important for cases when the cached module is being setup during the compilation,
    //      while the module which actually contains the func symbol is not yet parsed and the function is not
    //      assigned ip_addr yet
    if(fss.GetModule()?.name != name)
      return;

    if(fss._ip_addr == -1)
      throw new Exception("Func " + fss.GetFullTypePath() + " ip_addr is not set, module '" + name + "'");

    //caching declared data; serves as a guard that the symbol was set up
    fss._module = this;

    //TODO: there's definitely questionable code duplication - we add script functions
    //      to index when defining them in the scope them and here, when setting up the module
    func_index.index.Add(fss);
  }

  public INamed ResolveNamedByPath(NamePath path)
  {
    return ns.ResolveSymbolByPath(path);
  }

  //NOTE: the only version there is: of a module and of a file with modules. Bump it for any
  //      change a reader can't just skip, bytecode included
  public const byte FORMAT_VERSION = 3;

  public void ToStream(Stream dst, bool leave_open = false)
  {
    var w = new MsgPackDataWriter(dst);
    var ctx = SyncContext.NewWriter(w);

    w.WriteU8(FORMAT_VERSION);

    //NOTE: new fields go to the end only: a reader skips the ones it doesn't know about and
    //      keeps defaults for the ones the data doesn't have
    w.BeginContainer(-1);

    w.WriteString(name);
    w.WriteString(file_path);

    w.WriteI32(compiled.init_func_idx);

    Marshall.Sync(ctx, compiled.imports);

    compiled.type_refs.Index(ns);

    var type_ref_bytes =
      Marshall.WriteTypeRefs(compiled.type_refs, out var type_ref_offsets);
    Marshall.Sync(ctx, type_ref_offsets);
    w.WriteRaw(type_ref_bytes, type_ref_bytes.Length);

    var symb_bytes = Marshall.Obj2Bytes(ns, compiled.type_refs);
    w.WriteRaw(symb_bytes, symb_bytes.Length);

    WriteRaw(w, compiled.initcode);
    WriteRaw(w, compiled.bytecode);

    var constants = compiled.constants;
    Marshall.Sync(ctx, ref constants);

    w.WriteI32(gvar_index.Count);
    w.WriteI32(local_gvars_num);

    Marshall.Sync(ctx, compiled.ip2src_line.ips);
    Marshall.Sync(ctx, compiled.ip2src_line.lines);

    if(compiled.local_var_table != null)
    {
      var ms = new MemoryStream();
      using(var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
        compiled.local_var_table.Write(bw);
      w.WriteRaw(ms.GetBuffer(), (int)ms.Length);
    }
    else
      WriteRaw(w, null);

    w.EndContainer();

    if(!leave_open)
      dst.Dispose();
  }

  static void WriteRaw(MsgPackDataWriter w, byte[] bytes)
  {
    w.WriteRaw(bytes ?? Array.Empty<byte>(), bytes?.Length ?? 0);
  }

  //NOTE: null if there's nothing
  static byte[] ReadRaw(MsgPackDataReader r, bool pooled = false)
  {
    int len = 0;
    r.ReadRawBegin(ref len);
    var buf = pooled ? ArrayPool<byte>.Shared.Rent(len) : new byte[len];
    r.ReadRawEnd(buf);
    return len == 0 && !pooled ? null : buf;
  }

  public void ToFile(string file)
  {
    using(FileStream wfs = new FileStream(file, FileMode.Create, FileAccess.Write))
      ToStream(wfs);
  }

  public static ModuleDeclared FromStream(Types types, Stream src, INamedResolver resolver = null)
  {
    var module = new ModuleDeclared();

    if(resolver == null)
      resolver = module.ns.R();

    var symb_factory = new SymbolFactory(types, resolver);

    string name = "";
    string file_path = "";
    int init_func_idx = -1;
    var imports = new List<string>();
    int total_gvars_num = 0;
    int local_gvars_num = 0;
    Const[] constants = null;
    var type_refs = new TypeRefIndex();
    List<int> type_refs_offsets = new List<int>();
    var ip2src_line = new Ip2SrcLine();
    LocalVarTable local_var_table = null;

    var r = new MsgPackDataReader(src);
    var rctx = SyncContext.NewReader(r);

    byte version = 0;
    r.ReadU8(ref version);
    if(version != FORMAT_VERSION)
      throw new Exception("Unsupported module format version: " + version + ", expected: " + FORMAT_VERSION);

    r.BeginContainer();

    r.ReadString(ref name);
    r.ReadString(ref file_path);
    module.name = name;
    module.file_path = file_path;

    r.ReadI32(ref init_func_idx);

    Marshall.Sync(rctx, imports);

    Marshall.Sync(rctx, type_refs_offsets);
    byte[] type_refs_bytes = ReadRaw(r, pooled: true);

    byte[] symb_bytes = ReadRaw(r, pooled: true);

    byte[] initcode = ReadRaw(r);
    byte[] bytecode = ReadRaw(r);

    Marshall.Sync(rctx, ref constants);

    r.ReadI32(ref total_gvars_num);
    r.ReadI32(ref local_gvars_num);

    Marshall.Sync(rctx, ip2src_line.ips);
    Marshall.Sync(rctx, ip2src_line.lines);

    var local_var_table_bytes = ReadRaw(r);
    if(local_var_table_bytes != null)
    {
      using(var br = new BinaryReader(new MemoryStream(local_var_table_bytes), System.Text.Encoding.UTF8))
        local_var_table = LocalVarTable.Read(br);
    }

    r.EndContainer();

    var reader = new MsgPackDataReader(new MemoryStream(symb_bytes));
    var ctx = SyncContext.NewReader(reader);
    ctx.factory = symb_factory;
    ctx.type_refs = type_refs;
    ctx.type_refs_reader = new MsgPackDataReader(new MemoryStream(type_refs_bytes));
    ctx.type_refs_offsets = type_refs_offsets;

    Marshall.ReadTypeRefs(ctx);

    var module_ns = module.ns;
    Marshall.Sync(ctx, ref module_ns);
    module.ns = module_ns;

    module.ns.Link(types.ns);
    module.local_gvars_mark = local_gvars_num;

    ArrayPool<byte>.Shared.Return(symb_bytes);
    ArrayPool<byte>.Shared.Return(type_refs_bytes);

    var compiled = new CompiledModule(
      init_func_idx,
      imports,
      total_gvars_num,
      constants,
      type_refs,
      initcode,
      bytecode,
      ip2src_line
    );
    compiled.local_var_table = local_var_table;

    module.InitWithCompiled(compiled);
    module.AssignId();

    return module;
  }

  public static ModuleDeclared FromFile(string file, Types types)
  {
    using(FileStream rfs = new FileStream(file, FileMode.Open, FileAccess.Read))
      return FromStream(types, rfs);
  }
}

}
