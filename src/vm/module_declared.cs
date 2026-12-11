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

  //NOTE: a module as it is stored. New fields go to the end only: a reader skips the ones it
  //      doesn't know about and keeps defaults for the ones the data doesn't have
  struct Stored : IMarshallable
  {
    public string name;
    public string file_path;
    public int init_func_idx;
    public List<string> imports;
    //offsets into type_refs
    public List<int> type_ref_offsets;
    //NOTE: MsgPack of the type references and of the namespace, pooled once read
    public byte[] type_refs;
    public byte[] symbols;
    public byte[] initcode;
    public byte[] bytecode;
    public Const[] constants;
    public int total_gvars_num;
    public int local_gvars_num;
    public List<int> line_ips;
    public List<int> line_nums;
    //null without debug info
    public byte[] local_var_table;

    public void Sync(SyncContext ctx)
    {
      Marshall.Sync(ctx, ref name);
      Marshall.Sync(ctx, ref file_path);
      Marshall.Sync(ctx, ref init_func_idx);
      Marshall.Sync(ctx, imports);
      Marshall.Sync(ctx, type_ref_offsets);
      Marshall.SyncRaw(ctx, ref type_refs, pooled: true);
      Marshall.SyncRaw(ctx, ref symbols, pooled: true);
      Marshall.SyncRaw(ctx, ref initcode);
      Marshall.SyncRaw(ctx, ref bytecode);
      Marshall.Sync(ctx, ref constants);
      Marshall.Sync(ctx, ref total_gvars_num);
      Marshall.Sync(ctx, ref local_gvars_num);
      Marshall.Sync(ctx, line_ips);
      Marshall.Sync(ctx, line_nums);
      Marshall.SyncRaw(ctx, ref local_var_table);
    }
  }

  public void ToStream(Stream dst, bool leave_open = false)
  {
    compiled.type_refs.Index(ns);

    var stored = new Stored
    {
      name = name,
      file_path = file_path,
      init_func_idx = compiled.init_func_idx,
      imports = compiled.imports,
      initcode = compiled.initcode,
      bytecode = compiled.bytecode,
      constants = compiled.constants,
      total_gvars_num = gvar_index.Count,
      local_gvars_num = local_gvars_num,
      line_ips = compiled.ip2src_line.ips,
      line_nums = compiled.ip2src_line.lines,
    };
    stored.type_refs = Marshall.WriteTypeRefs(compiled.type_refs, out stored.type_ref_offsets);
    stored.symbols = Marshall.Obj2Bytes(ns, compiled.type_refs);

    if(compiled.local_var_table != null)
    {
      var ms = new MemoryStream();
      using(var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
        compiled.local_var_table.Write(bw);
      stored.local_var_table = ms.ToArray();
    }

    var w = new MsgPackDataWriter(dst);
    w.WriteU8(FORMAT_VERSION);
    Marshall.Sync(SyncContext.NewWriter(w), ref stored);

    if(!leave_open)
      dst.Dispose();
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

    var type_refs = new TypeRefIndex();
    var ip2src_line = new Ip2SrcLine();
    LocalVarTable local_var_table = null;

    var stored = new Stored
    {
      name = "",
      file_path = "",
      init_func_idx = -1,
      imports = new List<string>(),
      type_ref_offsets = new List<int>(),
      line_ips = ip2src_line.ips,
      line_nums = ip2src_line.lines,
    };

    var r = new MsgPackDataReader(src);

    byte version = 0;
    r.ReadU8(ref version);
    if(version != FORMAT_VERSION)
      throw new Exception("Unsupported module format version: " + version + ", expected: " + FORMAT_VERSION);

    Marshall.Sync(SyncContext.NewReader(r), ref stored);

    module.name = stored.name;
    module.file_path = stored.file_path;

    if(stored.local_var_table != null)
    {
      using(var br = new BinaryReader(new MemoryStream(stored.local_var_table), System.Text.Encoding.UTF8))
        local_var_table = LocalVarTable.Read(br);
    }

    var reader = new MsgPackDataReader(new MemoryStream(stored.symbols));
    var ctx = SyncContext.NewReader(reader);
    ctx.factory = symb_factory;
    ctx.type_refs = type_refs;
    ctx.type_refs_reader = new MsgPackDataReader(new MemoryStream(stored.type_refs));
    ctx.type_refs_offsets = stored.type_ref_offsets;

    Marshall.ReadTypeRefs(ctx);

    var module_ns = module.ns;
    Marshall.Sync(ctx, ref module_ns);
    module.ns = module_ns;

    module.ns.Link(types.ns);
    module.local_gvars_mark = stored.local_gvars_num;

    ArrayPool<byte>.Shared.Return(stored.symbols);
    ArrayPool<byte>.Shared.Return(stored.type_refs);

    var compiled = new CompiledModule(
      stored.init_func_idx,
      stored.imports,
      stored.total_gvars_num,
      stored.constants,
      type_refs,
      stored.initcode,
      stored.bytecode,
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
