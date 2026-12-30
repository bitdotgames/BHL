#if (BHL_PARSER || UNITY_EDITOR)

using System;
using System.Collections.Generic;
using Antlr4.Runtime;


namespace bhl
{

public partial class ANTLR_Processor
{
  private class ParserPass
  {
    public IAST ast;
    public IScope scope;

    public Namespace ns;
    public string ns_full_path;

    public bhlParser.VarDeclareOptAssignContext gvar_decl_ctx;
    public bhlParser.AssignExpContext gvar_assign_ctx;
    public GlobalVariableSymbol gvar_symb;

    public bhlParser.FuncDeclContext func_ctx;
    public AST_FuncDecl func_ast;
    public FuncSymbolScript func_symb;
    //null if it's not a generic one
    public Dictionary<string, ProxyType> type_params;

    public bhlParser.ClassDeclContext class_ctx;
    public ClassSymbolScript class_symb;
    public AST_ClassDecl class_ast;

    public bhlParser.InterfaceDeclContext iface_ctx;
    public InterfaceSymbolScript iface_symb;

    public bhlParser.EnumDeclContext enum_ctx;

    public ParserPass(IScope scope, Namespace ns, string ns_full_path)
    {
      this.scope = scope;
      this.ns = ns;
      this.ns_full_path = ns_full_path;
    }

    public ParserPass(IAST ast, IScope scope, ParserRuleContext ctx)
    {
      this.ast = ast;
      this.scope = scope;
      if(ctx is bhlParser.VarDeclareOptAssignContext vdoa)
      {
        this.gvar_decl_ctx = vdoa;
        this.gvar_assign_ctx = vdoa.assignExp();
        if(!IsValid(vdoa.varDeclare()))
          this.gvar_decl_ctx = null;
      }
      else if(ctx is bhlParser.FuncDeclContext fdc)
      {
        this.func_ctx = fdc;
        if(!IsValid(fdc))
          this.func_ctx = null;
      }
      else if(ctx is bhlParser.ClassDeclContext cdc)
      {
        this.class_ctx = cdc;
        if(!IsValid(cdc))
          this.class_ctx = null;
      }
      else if(ctx is bhlParser.InterfaceDeclContext idc)
      {
        this.iface_ctx = idc;
        if(!IsValid(idc))
          this.iface_ctx = null;
      }
      else if(ctx is bhlParser.EnumDeclContext edc)
      {
        this.enum_ctx = edc;
        if(!IsValid(edc))
          this.enum_ctx = null;
      }
    }

    public void Clear()
    {
      ast = null;
      scope = null;

      ns = null;

      gvar_decl_ctx = null;
      gvar_assign_ctx = null;
      gvar_symb = null;

      func_ctx = null;
      func_ast = null;
      func_symb = null;

      class_ctx = null;
      class_symb = null;
      class_ast = null;

      iface_ctx = null;
      iface_symb = null;

      enum_ctx = null;
    }
  }

  List<ParserPass> passes = new List<ParserPass>();

  List<(Symbol symb, bhlParser.AttrContext[] ctxs)> pending_attrs = new List<(Symbol, bhlParser.AttrContext[])>();

  //NOTE: on_phase gets the name of each phase done and the ms it took, over all the modules
  static public void ProcessAll(ProjectCompilationStateBundle proc_bundle, Action<string, double> on_phase = null)
  {
    var sw = System.Diagnostics.Stopwatch.StartNew();
    void Done(string phase)
    {
      on_phase?.Invoke(phase, sw.Elapsed.TotalMilliseconds);
      sw.Restart();
    }

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_Outline());
    Done("outline");

    var name2module = proc_bundle.GroupModulesByName();

    SetupCachedModules(
      name2module,
      proc_bundle,
      ModuleDeclared.SetupFlags.Namespaces |
      ModuleDeclared.SetupFlags.Imports |
      ModuleDeclared.SetupFlags.Gvars
    );
    Done("cached setup 1");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_LinkImports1(proc_bundle));
    Done("link imports 1");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_LinkImports2(proc_bundle));
    Done("link imports 2");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_LinkUsings());
    Done("link usings");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_ParseClassTypeParams());
    Done("parse class type params");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_ParseTypes1());
    Done("parse types 1");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_ParseTypes2());
    Done("parse types 2");

    //NOTE: a class caches what its interfaces inherit from, so these must be known in all files
    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_SetupTypes());
    Done("setup types");

    //NOTE: we may setup cached module classes only when processed classes
    //      are also setup
    SetupCachedModules(
      name2module,
      proc_bundle,
      ModuleDeclared.SetupFlags.Funcs |
      ModuleDeclared.SetupFlags.Classes
    );
    Done("cached setup 2");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_ParseAttrs());
    Done("parse attrs");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_ParseFuncBodies());
    Done("parse func bodies");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_CheckUnusedImports());
    Done("check unused imports");

    foreach(var kv in proc_bundle.file2proc)
      WrapError(kv.Value, () => kv.Value.Phase_SetResult());
  }

  static void WrapError(ANTLR_Processor proc, Action action)
  {
    try
    {
      action();
    }
    catch(Exception e)
    {
      if(e is ICompileError ce)
        proc.errors.Add(ce);
      else
        //NOTE: let's turn other exceptions into BuildErrors
        proc.errors.Add(new BuildError(proc.module.file_path, e));
    }
  }

  static void SetupCachedModules(
    Dictionary<string, ModuleDeclared> name2module,
    ProjectCompilationStateBundle proc_bundle,
    ModuleDeclared.SetupFlags flags
  )
  {
    if(proc_bundle.file2cached == null)
      return;

    foreach(var kv in proc_bundle.file2cached)
    {
      if(!kv.Value.is_compiled)
        kv.Value.Setup(name => name2module[name], flags);
    }
  }


  internal void Phase_Outline()
  {
    types_are_setup = false;
    pending_type_args.Clear();

    root_ast = new AST_Module(module.name);

    passes.Clear();
    pending_attrs.Clear();

    PushAST(root_ast);
    VisitProgram((bhlParser.ProgramContext)parsed.parse_tree);
    PopAST();

    for(int p = 0; p < passes.Count; ++p)
    {
      var pass = passes[p];

      PushScope(pass.scope);

      Pass_OutlineNamespace(pass);

      Pass_OutlineGlobalVar(pass);

      Pass_OutlineInterfaceDecl(pass);

      Pass_OutlineClassDecl(pass);

      Pass_OutlineFuncDecl(pass);

      Pass_OutlineEnumDecl(pass);

      PopScope();
    }
  }

  internal void Phase_LinkImports1(ProjectCompilationStateBundle proc_bundle)
  {
    var already_imported = new HashSet<ModuleDeclared>();

    //NOTE: getting a copy of keys since we might modify the dictionary during traversal
    var keys = new List<bhlParser.MimportContext>(raw_imports_parsed.Keys);
    foreach (var k in keys)
    {
      var import = raw_imports_parsed[k];

      if(!ResolveImportedModule(import, proc_bundle, out var imported_module))
        continue;

      //protection against self import
      if(imported_module.name == module.name)
      {
        raw_imports_parsed.Remove(k);
        continue;
      }

      //NOTE: let's remove duplicated imports
      if(already_imported.Contains(imported_module))
      {
        AddError(k, "already imported '" + import + "'");
        raw_imports_parsed.Remove(k);
        continue;
      }

      already_imported.Add(imported_module);

      try
      {
        //TODO: should this be in this phase?
        module.ns.Link(imported_module.ns);
      }
      catch (SymbolError se)
      {
        errors.Add(se);
        continue;
      }
    }
  }

  //NOTE: runs once the imports are linked, since a 'using' usually names a namespace some
  //      import brought in. Linking is non transitive at the member level (TryLink walks
  //      'other.members', not 'other.links'), so this doesn't leak to modules importing us -
  //      same scoping as C#'s file level using
  internal void Phase_LinkUsings()
  {
    foreach(var ctx in raw_usings_parsed)
    {
      string path = ctx.dotName().GetText();

      var symb = module.ns.ResolveSymbolByPath(new NamePath(path));

      if(symb == null)
      {
        AddError(ctx, "namespace '" + path + "' not found");
        continue;
      }

      if(!(symb is Namespace ns))
      {
        AddError(ctx, "'" + path + "' is not a namespace");
        continue;
      }

      if(ns == module.ns)
      {
        AddError(ctx, "invalid using '" + path + "'");
        continue;
      }

      try
      {
        if(ctx.NAME() != null)
        {
          //NOTE: an alias is just a namespace of its own linking to the target - the same
          //      shape an import shadow already has, so nothing new has to resolve it
          var alias = new Namespace(module, ctx.NAME().GetText());
          alias.is_alias = true;
          alias.LinkWithLinked(ns);
          module.ns.Define(alias);
        }
        else
          module.ns.LinkWithLinked(ns);
      }
      catch(SymbolError se)
      {
        errors.Add(se);
      }
    }
  }

  internal void Phase_LinkImports2(ProjectCompilationStateBundle proc_bundle)
  {
    if(raw_imports_parsed.Count == 0)
      return;

    var ast_import = new AST_Import();

    foreach(var kv in raw_imports_parsed)
    {
      if(!ResolveImportedModule(kv.Value, proc_bundle, out var imported_module))
      {
        //NOTE: 'import "std"' written the old way - say what it is now
        string native_name = Types.NATIVE_MODULE_PREFIX + kv.Value.Replace('/', Types.NATIVE_MODULE_PREFIX);
        if(_types.FindRegisteredModule(native_name) != null)
          AddError(kv.Key, "invalid import '" + kv.Value + "': a native module is imported as '" + native_name + "'");
        else
          AddError(kv.Key, "invalid import '" + kv.Value + "'");
        continue;
      }

      module.AddImportedGlobalVars(imported_module);

      imports.Add(imported_module);
      import_to_ctx[imported_module] = kv.Key;
      ast_import.module_names.Add(imported_module.name);
    }

    //let's force it to be the first one
    root_ast.children.Insert(0, ast_import);
  }

  //NOTE: these must be known in all files before the first Stack<int>
  internal void Phase_ParseClassTypeParams()
  {
    foreach(var pass in passes)
    {
      if(pass.class_symb == null || pass.class_ctx?.typeParams() == null)
        continue;

      PushScope(pass.scope);
      ParseTypeParams(pass, pass.class_ctx.typeParams());
      PopScope();

      pass.class_symb.type_params = new List<TypeParamType>();
      foreach(var tp in pass.type_params.Values)
        pass.class_symb.type_params.Add((TypeParamType)tp.Get());

      foreach(var (param, type) in MakeFactoryTypes(pass))
        pass.class_symb.Define(new FieldSymbolScript(new Origin(), Generics.FactoryName(param), type));
    }
  }

  internal void Phase_ParseTypes1()
  {
    for(int p = 0; p < passes.Count; ++p)
    {
      var pass = passes[p];

      PushScope(pass.scope);

      Pass_ParseInterfaceMethods(pass);

      Pass_AddClassExtensions(pass);

      Pass_ParseClassMembersTypes(pass);

      Pass_ParseFuncSignature_1(pass);

      PopScope();
    }
  }

  internal void Phase_ParseTypes2()
  {
    for(int p = 0; p < passes.Count; ++p)
    {
      var pass = passes[p];

      PushScope(pass.scope);

      Pass_ParseFuncSignature_2(pass);

      Pass_AddInterfaceExtensions(pass);

      PopScope();
    }
  }

  internal void Phase_SetupTypes()
  {
    for(int p = 0; p < passes.Count; ++p)
    {
      var pass = passes[p];

      PushScope(pass.scope);

      Pass_SetupClass(pass);

      Pass_ParseGlobalVar(pass);

      PopScope();
    }
  }

  //NOTE: only collected while outlining: names and args resolve once everything is declared
  void OutlineAttrs(ParserRuleContext ctx, Symbol symb)
  {
    var attrs =
      ctx is bhlParser.InterfaceFuncDeclContext ifd ? ifd.attr() :
      ctx.Parent is bhlParser.DeclContext d ? d.attr() :
      ctx.Parent is bhlParser.ClassMemberContext cm ? cm.attr() :
      null;

    if(attrs?.Length > 0)
      pending_attrs.Add((symb, attrs));
  }

  internal void Phase_ParseAttrs()
  {
    foreach(var (symb, ctxs) in pending_attrs)
    {
      PushScope(symb.scope);
      foreach(var ctx in ctxs)
        ParseAttr(symb, ctx);
      PopScope();
    }
  }

  void ParseAttr(Symbol symb, bhlParser.AttrContext ctx)
  {
    if(ctx.dotName() == null)
      return;

    string name = ctx.dotName().GetText();

    LSP_AddSemanticToken(ctx.AT(), SemanticToken.Decorator);
    LSP_AddSemanticToken(ctx.dotName(), SemanticToken.Decorator);

    var attr_symb = curr_scope.ResolveSymbolByPath(name) as AttrSymbol;
    if(attr_symb == null)
    {
      AddError(ctx.dotName(), "attribute '" + name + "' not found");
      return;
    }

    var path = ctx.dotName().memberAccess();
    LSP_SetSymbol(path.Length > 0 ? path[path.Length - 1].NAME() : ctx.dotName().NAME(), attr_symb);

    var exps = ctx.exp();
    if(exps.Length != attr_symb.arg_types.Length)
    {
      AddError(ctx.dotName(), "attribute '" + name + "' expects " + attr_symb.arg_types.Length + " argument(s)");
      return;
    }

    var args = new Const[exps.Length];
    for(int i = 0; i < exps.Length; ++i)
    {
      int errors_num = errors.Count;

      var interim = new AST_Interim();
      PushAST(interim);
      Visit(exps[i]);
      PopAST();

      if(errors.Count != errors_num)
        return;

      if(!TryFoldConst(interim, out args[i]))
      {
        AddError(exps[i], "attribute argument must be a constant");
        return;
      }

      if(!_types.CheckAssign(attr_symb.arg_types[i].Get(), Annotate(exps[i]), errors))
        return;
    }

    if(symb.attrs == null)
      symb.attrs = new List<SymbolAttr>();
    symb.attrs.Add(new SymbolAttr { name = attr_symb.GetFullTypePath().ToString(), args = args });
  }

  static bool TryFoldConst(AST_Interim interim, out Const res)
  {
    res = default;

    if(interim.children.Count != 1)
      return false;

    var ast = interim.children[0];

    bool neg = false;
    if(ast is AST_UnaryOpExp unary && unary.type == EnumUnaryOp.NEG && unary.children.Count == 1)
    {
      neg = true;
      ast = unary.children[0];
    }

    if(!(ast is AST_Literal lit))
      return false;

    if(neg && lit.type != ConstType.INT && lit.type != ConstType.FLT)
      return false;

    res = new Const(lit.type, neg ? -lit.nval : lit.nval, lit.sval);
    return true;
  }

  internal void Phase_ParseFuncBodies()
  {
    CheckPendingTypeArgs();

    for(int p = 0; p < passes.Count; ++p)
    {
      var pass = passes[p];

      PushScope(pass.scope);

      Pass_ParseClassMethodsBlocks(pass);

      Pass_ParseFuncBlock(pass);

      PopScope();
    }
  }

  internal void Phase_CheckUnusedImports()
  {
    if(imports.Count == 0)
      return;

    var used_modules = new HashSet<ModuleDeclared>();
    foreach(var ann in annotated_nodes.Values)
    {
      if(ann.lsp_symbol == null)
        continue;
      var m = ann.lsp_symbol.scope?.GetModule();
      if(m != null)
        used_modules.Add(m);
    }

    foreach(var imported_module in imports)
    {
      if(used_modules.Contains(imported_module))
        continue;
      if(!import_to_ctx.TryGetValue(imported_module, out var ctx))
        continue;

      warnings.Add(new ParseWarning(module, ctx.NORMALSTRING(), tokens,
        $"Unused import '{imported_module.name}'"));
    }
  }

  internal void Phase_SetResult()
  {
    result = new Result(module, _types, root_ast, errors, warnings);
    // Mark the module so SetupCachedModules skips it in future incremental cycles
    // when this module appears in file2cached instead of file2proc.
    module.is_compiled = true;
  }

  void AddPass(ParserRuleContext ctx, IScope scope, IAST ast)
  {
    passes.Add(new ParserPass(ast, scope, ctx));
  }

  void Pass_OutlineFuncDecl(ParserPass pass)
  {
    if(pass.func_ctx == null)
      return;

    LSP_AddSemanticToken(pass.func_ctx.FUNC(), SemanticToken.Keyword);
    LSP_AddSemanticToken(pass.func_ctx.NAME(), SemanticToken.Function, SemanticModifier.Definition);

    foreach(var attr in pass.func_ctx.funcAttribs())
      LSP_AddSemanticToken(attr, SemanticToken.Keyword);

    string name = pass.func_ctx.NAME().GetText();

    var func_ann = Annotate(pass.func_ctx);
    pass.func_symb = new FuncSymbolScript(func_ann, new FuncSignature(), name);

    foreach(var attr in pass.func_ctx.funcAttribs())
    {
      var attr_type = FuncAttrib.None;

      if(attr.CORO() != null)
      {
        attr_type = FuncAttrib.Coro;
        LSP_AddSemanticToken(attr.CORO(), SemanticToken.Keyword);
      }
      else if(attr.STATIC() != null)
      {
        attr_type = FuncAttrib.Static;
        LSP_AddSemanticToken(attr.STATIC(), SemanticToken.Keyword);
      }
      else
      {
        //we can proceed after this error
        AddError(attr, "improper usage of attribute");
        continue;
      }

      if(pass.func_symb.attribs.HasFlag(attr_type))
        AddError(attr, "this attribute is set already");

      pass.func_symb.attribs |= attr_type;
    }

    if(!pass.scope.TryDefine(pass.func_symb, out SymbolError err))
    {
      AddError(pass.func_ctx.NAME(), err.Message);
      pass.Clear();
      return;
    }

    LSP_SetSymbol(pass.func_ctx.NAME(), pass.func_symb);
    OutlineAttrs(pass.func_ctx, pass.func_symb);
    pass.func_ast = new AST_FuncDecl(pass.func_symb, pass.func_ctx.Stop.Line);
    pass.ast.AddChild(pass.func_ast);
  }

  void Pass_ParseFuncSignature_1(ParserPass pass)
  {
    if(pass.func_symb == null)
      return;

    ParseTypeParams(pass, pass.func_ctx.typeParams());

    type_params = pass.type_params;
    pass.func_symb.signature = ParseFuncSignature(
      pass.func_symb.attribs.HasFlag(FuncAttrib.Coro),
      ParseType(pass.func_ctx.retType()),
      pass.func_ctx.funcParams()
    );
    type_params = null;

    if(pass.type_params != null)
      pass.func_symb.signature.arg_types.InsertRange(0, MakeFactoryTypes(pass).ConvertAll(f => f.type));

    CheckTypeParamsAreUsed(pass);
  }

  static List<(TypeParamType param, ProxyType type)> MakeFactoryTypes(ParserPass pass)
  {
    var res = new List<(TypeParamType, ProxyType)>();
    foreach(var tp in pass.type_params.Values)
      if(tp.Get() is TypeParamType param && param.Constraint == TypeParamType.NEW)
        res.Add((param, new ProxyType(new FuncSignature(0, tp))));
    return res;
  }

  void DeclareFactoryArgs(ParserPass pass)
  {
    if(pass.type_params == null)
      return;

    foreach(var (param, type) in MakeFactoryTypes(pass))
    {
      var arg = new FuncArgSymbol(new Origin(), Generics.FactoryName(param), type);
      pass.func_symb.Define(arg);
      pass.func_ast.fparams().AddChild(new AST_VarDecl(arg, pass.func_ctx.Start.Line));
    }
  }

  void ParseTypeParams(ParserPass pass, bhlParser.TypeParamsContext ctx)
  {
    if(ctx == null)
      return;

    pass.type_params = new Dictionary<string, ProxyType>();
    foreach(var tp in ctx.typeParam())
    {
      var name = tp.NAME();
      if(name == null)
        continue;
      LSP_AddSemanticToken(name, SemanticToken.Type);
      LSP_AddSemanticToken(tp.NEW(), SemanticToken.Keyword);

      if(!pass.type_params.TryAdd(name.GetText(), new ProxyType(ParseTypeParam(tp, name.GetText(), pass.type_params.Count))))
        AddError(name, $"already defined type parameter '{name.GetText()}'");
    }
  }

  TypeParamType ParseTypeParam(bhlParser.TypeParamContext ctx, string name, int idx)
  {
    if(ctx.NEW() != null)
      return new TypeParamType(name, idx, TypeParamType.NEW);

    var constraint = ctx.nsName();
    if(constraint == null)
      return new TypeParamType(name, idx);

    if(constraint.GetText() == TypeParamType.COMPARABLE)
    {
      LSP_AddSemanticToken(constraint.dotName().NAME(), SemanticToken.Keyword);
      return new TypeParamType(name, idx, TypeParamType.COMPARABLE);
    }

    LSP_AddSemanticToken(constraint.dotName().NAME(), SemanticToken.Type);
    var iface = curr_scope.R().T(constraint.GetText());
    if(!(iface.Get() is InterfaceSymbol))
    {
      AddError(constraint, $"unknown constraint '{constraint.GetText()}', expected an interface, '{TypeParamType.COMPARABLE}' or '{TypeParamType.NEW}'");
      return new TypeParamType(name, idx);
    }
    LSP_SetSymbol(constraint.dotName().NAME(), (Symbol)iface.Get());
    return new TypeParamType(name, idx, iface);
  }

  void CheckTypeParamsAreUsed(ParserPass pass)
  {
    if(pass.type_params == null)
      return;

    var used = Generics.GetTypeParams(pass.func_symb.signature);
    foreach(var ctx in pass.func_ctx.typeParams().typeParam())
    {
      if(ctx.NAME() is {} name && !used.Exists(tp => tp.GetName() == name.GetText()))
        AddError(name, $"type parameter '{name.GetText()}' isn't used in the signature");
    }
  }

  //NOTE: a script func is defined into its scope before its signature is parsed, so at that
  //      point a name already taken looks like an overload whatever it really is. Here the
  //      signature is known, and the ones declared before this have theirs too
  //NOTE: these loops walk a class's declarations in source order and a name may carry several
  //      of them, so the nth declaration under a name is the nth symbol under it. Finding one
  //      by name alone would hand every declaration the first
  static FuncSymbolScript NthFuncNamed(List<Symbol> all, int nth)
  {
    int seen = 0;
    for(int i = 0; i < all.Count; ++i)
    {
      if(all[i] is FuncSymbolScript fs)
      {
        if(seen == nth)
          return fs;
        ++seen;
      }
    }
    return null;
  }

  static string MethodName(bhlParser.FuncDeclContext fd, string class_name)
  {
    string name = fd.NAME().GetText();
    return name == class_name ? ClassSymbol.CTOR_NAME : name;
  }

  static bool IsCtor(FuncSymbol fs)
  {
    return fs != null && fs.name == ClassSymbol.CTOR_NAME && fs.scope is ClassSymbol;
  }

  static bool IsBaseCtorCall(bhlParser.StatementContext stm)
  {
    var chain = (stm as bhlParser.StmChainExpContext)?.chainExp();
    return chain?.name()?.GetText() == "base" && chain.chainExpItem().Length > 0 &&
           chain.chainExpItem()[0].callArgs() != null;
  }

  //NOTE: constructors of the nearest class that declares any: a class without its own
  //      is created by its base's
  static List<FuncSymbol> FindCtors(ClassSymbol cl)
  {
    for(; cl != null; cl = cl.super_class)
    {
      var res = new List<FuncSymbol>();
      foreach(var s in cl.members.FindAll(ClassSymbol.CTOR_NAME))
        if(s is FuncSymbol fs)
          res.Add(fs);
      if(res.Count > 0)
        return res;
    }
    return null;
  }

  AST_Return CtorReturn(FuncSymbol ctor, int line)
  {
    var ret = new AST_Return(line);
    ret.num = 1;
    ret.AddChild(new AST_VarRead(line, ctor.Resolve("this")));
    return ret;
  }

  //NOTE: a name carrying several signatures is tried one at a time and the first that takes
  //      these arguments wins, the last one reports its errors so a call matching nothing says why
  AST_Invoke PickOverload(
    List<FuncSymbol> candidates, bhlParser.CallArgsContext cargs,
    bool is_method, int line, Antlr4.Runtime.Tree.ITerminalNode name = null, VariableSymbol ctx_var = null,
    IType instance_type = null)
  {
    for(int ci = 0; ci < candidates.Count; ++ci)
    {
      var cand = candidates[ci];

      AST_Invoke attempt;
      if(is_method)
        //NOTE: attach receiver variable for proper method dispatch
        attempt = new AST_CallMethod(line, cand, 0, name) { ctx_var = ctx_var };
      else
        attempt = new AST_CallFunc(line, cand, 0, name);

      attempt.type_args = Generics.GetClassTypeArgs(instance_type);

      int errors_before = ErrorsCount;
      AddCallArgs(cand, cargs, attempt);

      if(ErrorsCount == errors_before || ci == candidates.Count - 1)
        return attempt;

      TruncateErrors(errors_before);
    }
    return null;
  }

  int method_ptrs_num;

  //NOTE: 'obj.Method' as a value is a hidden lambda calling the method on the object, which
  //      is on the stack by now and gets captured
  bool AddMethodPtr(Antlr4.Runtime.Tree.ITerminalNode place, FuncSymbol method)
  {
    if(PeekFuncDecl() == null)
    {
      AddError(place, "method pointers are only allowed inside functions");
      return false;
    }

    int args_num = method.GetTotalArgsNum();
    for(int i = 0; i < args_num; ++i)
    {
      if(method.GetArg(i).is_ref)
      {
        AddError(place, "pointers to methods with 'ref' arguments are not supported");
        return false;
      }
    }

    int line = place.Symbol.Line;
    string suffix = Hash.CRC32(module.name) + "_mptr_" + line + "_" + place.Symbol.Column + "_" + (method_ptrs_num++);

    var self = new VariableSymbol(Annotate(place), "$self_" + suffix, new ProxyType((IType)method.scope));
    curr_scope.Define(self);
    PeekAST().AddChild(new AST_VarWrite(line, self));

    var upvals = new List<AST_UpVal>();
    var lmb = new LambdaSymbol(
      Annotate(place), "$_" + suffix, method.signature,
      upvals, new Dictionary<VariableSymbol, UpvalMode>(), func_decl_stack
    );
    lmb.scope = curr_scope;

    var call = new AST_CallMethod(line, method, FuncArgsInfo.GetBits(args_num));
    for(int i = 0; i < args_num; ++i)
    {
      var arg = new FuncArgSymbol(method.GetArg(i).name, method.signature.arg_types[i]);
      lmb.Define(arg);
      call.AddChild(new AST_VarRead(line, arg));
    }

    //the captured object goes right after the arguments
    var captured = new VariableSymbol(self.origin, self.name, self.type);
    captured._upvalue = self;
    captured._upvalue_mode = UpvalMode.COPY;
    captured.scope = lmb;
    captured.scope_idx = lmb._local_vars_num++;
    upvals.Add(new AST_UpVal(captured, self, UpvalMode.COPY, line));

    var ast = new AST_LambdaDecl(lmb, false, upvals, line);
    AST_Tree body = new AST_FuncBody();
    ast.block().AddChild(body);

    var ret_type = method.GetReturnType();
    if(ret_type != Types.Void)
    {
      var ret = new AST_Return(line);
      ret.num = ret_type is TupleType tuple ? tuple.Count : 1;
      body.AddChild(ret);
      body = ret;
    }
    body.AddChild(new AST_VarRead(line, captured));
    body.AddChild(call);

    PeekAST().AddChild(ast);
    return true;
  }

  //NOTE: goes right after the instance is created, cargs is null for 'new Foo' and '{..}'
  void AddFactories(ParserRuleContext ctx, IType type)
  {
    if(!(type is ClassSymbolScript cs && cs.GetGenericDecl() is {} decl))
      return;

    if(Generics.HasTypeParams(type))
    {
      if(curr_scope.ResolveWithFallback("this") is VariableSymbol self && (self.type.Get() as ClassSymbolScript)?.type_params != null)
      {
        var read_self = new AST_VarRead(ctx.Start.Line, self);
        if(PeekAST() is AST_New ast_new)
          ast_new.self = read_self;
        else
          ((AST_JsonObj)PeekAST()).self = read_self;
      }
      else
      {
        AddError(ctx, $"can't create an instance of '{decl.name}<..>' here: its type arguments are unknown in the runtime");
        return;
      }
    }

    var type_args = cs.GetTypeArgs();
    for(int i = 0; i < type_args.Count; ++i)
    {
      if(decl.type_params[i].Constraint != TypeParamType.NEW)
        continue;
      var name = Generics.FactoryName(decl.type_params[i]);
      var ast = new AST_JsonPair(type, name, ((FieldSymbol)decl.Resolve(name)).scope_idx, ctx.Start.Line);
      ast.AddChild(MakeFactory(ctx, type_args[i].Get()));
      PeekAST().AddChild(ast);
    }
  }

  void AddCtorCall(ParserRuleContext ctx, IType type, bhlParser.CallArgsContext cargs)
  {
    AddFactories(ctx, type);

    var ctors = FindCtors(type as ClassSymbol);
    if(ctors == null)
    {
      if(cargs?.callArgsList() != null)
        AddError(cargs, "type '" + type.GetName() + "' has no constructor");
      return;
    }

    //NOTE: without (..) there's no place to report an argument at
    if(cargs == null && ctors.RemoveAll(c => c.GetRequiredArgsNum() > 0) > 0 && ctors.Count == 0)
    {
      AddError(ctx, "type '" + type.GetName() + "' has no constructor without arguments");
      return;
    }
    var call = PickOverload(ctors, cargs, is_method: true, ctx.Start.Line, instance_type: type);
    //NOTE: the type's name stays a reference to the class, go-to-definition looks here
    if(cargs != null)
      LSP_SetSymbol(cargs, call.symbol);
    PeekAST().AddChild(call);
  }

  //NOTE: cargs is null for the call a constructor makes when it has no 'base(..)' of its own
  void AddBaseCtorCall(ParserRuleContext ctx, bhlParser.CallArgsContext cargs)
  {
    var ctor = PeekFuncDecl();
    var ctors = FindCtors((ctor.scope as ClassSymbol)?.super_class);
    if(ctors == null)
    {
      if(cargs != null)
        AddError(cargs, "base class has no constructor");
      return;
    }

    if(cargs == null && ctors.RemoveAll(c => c.GetRequiredArgsNum() > 0) > 0 && ctors.Count == 0)
    {
      AddError(ctx, "base class has no constructor without arguments, call one with base(..)");
      return;
    }

    PeekAST().AddChild(new AST_VarRead(ctx.Start.Line, ctor.Resolve("this")));
    var call = PickOverload(ctors, cargs, is_method: true, ctx.Start.Line);
    if(cargs != null)
      LSP_SetSymbol(cargs, call.symbol);
    PeekAST().AddChild(call);

    if(cargs == null)
      PeekAST().AddChild(new AST_PopValue());
  }

  void CheckSignatureIsFree(FuncSymbol fs, Antlr4.Runtime.Tree.IParseTree name)
  {
    //NOTE: an override is meant to repeat its base's signature
    if(fs.attribs.HasFlag(FuncAttrib.Override))
      return;

    List<Symbol> all = null;
    if(fs.scope is Namespace ns)
      all = ns.ResolveAll(fs.name);
    else if(fs.scope is ClassSymbol cs)
      all = cs.ResolveAll(fs.name);
    else if(fs.scope is InterfaceSymbol ifs)
      all = ifs.ResolveAll(fs.name);

    if(all == null)
      return;

    for(int i = 0; i < all.Count; ++i)
    {
      if(all[i] == fs || !(all[i] is FuncSymbol other))
        continue;

      //NOTE: the one declared later reports it, so the error lands where the name was taken
      //      a second time rather than where it was first used
      if(other.scope == fs.scope &&
         other is IScopeIndexed oi && fs is IScopeIndexed fi && oi.scope_idx > fi.scope_idx)
        continue;

      //NOTE: constructors are not inherited by name
      if(IsCtor(fs) && other.scope != fs.scope)
        continue;

      if(SymbolsStorage.SameSignature(other, fs))
      {
        AddError(name, "already defined symbol '" + fs.name + "'");
        return;
      }
    }
  }

  void Pass_ParseFuncSignature_2(ParserPass pass)
  {
    if(pass.func_symb == null)
      return;

    //NOTE: in this phase every signature of the previous one is parsed, so a name carrying
    //      several of them can finally be told from a redefinition
    CheckSignatureIsFree(pass.func_symb, pass.func_ctx.NAME());

    DeclareFactoryArgs(pass);

    type_params = pass.type_params;
    ParseFuncParams(pass.func_ctx, pass.func_ast);
    type_params = null;

    ValidateModuleInitFunc(pass);

    Annotate(pass.func_ctx).eval_type = pass.func_symb.GetReturnType();
  }

  void ValidateModuleInitFunc(ParserPass pass)
  {
    if(pass.func_symb.attribs.HasFlag(FuncAttrib.Static) &&
       pass.func_symb.name == "init")
    {
      if(pass.func_symb.attribs.HasFlag(FuncAttrib.Coro))
        AddError(pass.func_symb.origin, "module 'init' function can't be a coroutine");

      if(pass.func_symb.GetTotalArgsNum() > 0)
        AddError(pass.func_symb.origin, "module 'init' function can't have any arguments");

      if(pass.func_symb.GetReturnType() != Types.Void)
        AddError(pass.func_symb.origin, "module 'init' function must be void");
    }
  }

  void Pass_ParseFuncBlock(ParserPass pass)
  {
    if(pass.func_ctx == null || pass.func_ast?.symbol == null)
      return;

    PushScope(pass.func_ast.symbol);
    type_params = pass.type_params;
    ParseFuncBlock(pass.func_ctx, pass.func_ctx.block(), pass.func_ctx.retType(), pass.func_ast);
    type_params = null;
    PopScope();
  }

  void ParseFuncBlock(ParserRuleContext ctx, bhlParser.BlockContext block_ctx, bhlParser.RetTypeContext ret_ctx,
    AST_FuncDecl func_ast)
  {
    bool is_ctor = IsCtor(func_ast.symbol);

    PushAST(func_ast.block());
    if(is_ctor)
    {
      var stms = block_ctx?.statement();
      base_ctor_call = stms?.Length > 0 && IsBaseCtorCall(stms[0]) ? stms[0] : null;
      if(base_ctor_call == null)
        AddBaseCtorCall(ctx, null);
    }
    ProcBlock(new AST_FuncBody(), block_ctx?.statement());
    if(is_ctor)
      PeekAST().AddChild(CtorReturn(func_ast.symbol, func_ast.last_line_num));
    PopAST();

    if(!is_ctor && func_ast.symbol.GetReturnType() != Types.Void && !return_found.Contains(func_ast.symbol))
      AddError(ret_ctx, "matching 'return' statement not found");

    if(func_ast.symbol.attribs.HasFlag(FuncAttrib.Coro) && !has_yield_calls.Contains(func_ast.symbol))
      AddWarning(ctx, "coro function has no yield calls");
  }

  void Pass_OutlineNamespace(ParserPass pass)
  {
    if(pass.ns == null)
      return;

    //let's define a namespace only if it's not defined yet in some scope
    if(pass.ns.scope != null)
      return;

    curr_scope.Define(pass.ns);
  }

  void Pass_OutlineGlobalVar(ParserPass pass)
  {
    if(pass.gvar_decl_ctx == null)
      return;

    var vd = pass.gvar_decl_ctx.varDeclare();

    pass.gvar_symb = new GlobalVariableSymbol(Annotate(vd.NAME()), vd.NAME().GetText(), new ProxyType());
    pass.gvar_symb.is_module_local = pass.gvar_decl_ctx.STATIC() != null;

    LSP_AddSemanticToken(pass.gvar_decl_ctx.STATIC(), SemanticToken.Keyword);
    LSP_SetSymbol(vd.NAME(), pass.gvar_symb);
    OutlineAttrs(pass.gvar_decl_ctx, pass.gvar_symb);

    if(!curr_scope.TryDefine(pass.gvar_symb, out SymbolError err))
    {
      AddError(vd.NAME(), err.Message);
      pass.Clear();
    }
  }

  void Pass_OutlineInterfaceDecl(ParserPass pass)
  {
    if(pass.iface_ctx?.NAME() == null)
      return;

    LSP_AddSemanticToken(pass.iface_ctx.INTERFACE(), SemanticToken.Keyword);
    LSP_AddSemanticToken(pass.iface_ctx.NAME(), SemanticToken.Class);

    var name = pass.iface_ctx.NAME().GetText();

    pass.iface_symb = new InterfaceSymbolScript(Annotate(pass.iface_ctx), name);
    LSP_SetSymbol(pass.iface_ctx.NAME(), pass.iface_symb);
    OutlineAttrs(pass.iface_ctx, pass.iface_symb);

    if(!pass.scope.TryDefine(pass.iface_symb, out SymbolError err))
    {
      AddError(pass.iface_ctx.NAME(), err.Message);
      pass.Clear();
    }
  }

  void Pass_ParseInterfaceMethods(ParserPass pass)
  {
    if(pass.iface_ctx?.NAME() == null)
      return;

    for(int i = 0; i < pass.iface_ctx.interfaceFuncDecl().Length; ++i)
    {
      var fd = pass.iface_ctx.interfaceFuncDecl()[i];

      LSP_AddSemanticToken(fd.FUNC(), SemanticToken.Keyword);

      if(fd.NAME() == null)
      {
        AddError(fd, "incomplete parsing context");
        return;
      }

      int default_args_num;
      var sig = ParseFuncSignature(fd.CORO() != null, ParseType(fd.retType()), fd.funcParams(), out default_args_num);
      if(default_args_num != 0)
      {
        AddError(fd.funcParams().funcParamDeclare()[sig.arg_types.Count - default_args_num],
          "default argument value is not allowed in this context");
        return;
      }

      var func_symb = new FuncSymbolScript(
        Annotate(fd),
        sig,
        fd.NAME().GetText()
      );
      if(!pass.iface_symb.TryDefine(func_symb, out SymbolError err))
      {
        AddError(fd.NAME(), err.Message);
        return;
      }

      LSP_SetSymbol(fd.NAME(), func_symb);
      OutlineAttrs(fd, func_symb);

      var func_params = fd.funcParams();
      if(func_params != null)
      {
        PushScope(func_symb);
        //NOTE: we push some dummy interim AST and later
        //      simply discard it since we don't care about
        //      func args related AST for interfaces
        PushAST(new AST_Interim());
        TryVisit(func_params);
        PopAST();
        PopScope();
      }
    }
  }

  //NOTE: the 'ext == symb' checks in the passes below only catch a direct self-inheritance;
  //      a longer chain (class A : B, class B : A) has to be rejected here too, since nothing
  //      downstream guards against it - ClassSymbol.DoSetupMembers would recurse until the
  //      stack blows (an uncatchable StackOverflowException, i.e. the whole process dies),
  //      while the interface side would silently accept it instead. Whichever symbol of the
  //      cycle is processed last sees the already established links and trips the check.
  static bool InheritsFrom(ClassSymbol start, ClassSymbol target)
  {
    for(var curr = start; curr != null; curr = curr.super_class)
    {
      if(curr == target)
        return true;
    }
    return false;
  }

  //NOTE: 'inherits' is a graph (a diamond is legal), hence the explicit 'seen' set - it also
  //      keeps this terminating regardless of the state it's handed
  static bool InheritsFrom(InterfaceSymbol start, InterfaceSymbol target, HashSet<InterfaceSymbol> seen)
  {
    if(start == target)
      return true;

    if(!seen.Add(start))
      return false;

    for(int i = 0; i < start.inherits.Count; ++i)
    {
      if(InheritsFrom(start.inherits[i], target, seen))
        return true;
    }
    return false;
  }

  void Pass_AddInterfaceExtensions(ParserPass pass)
  {
    if(pass.iface_ctx?.NAME() == null)
      return;

    if(pass.iface_ctx.extensions() != null)
    {
      var inherits = new List<InterfaceSymbol>();
      var ext_names = pass.iface_ctx.extensions().nsName();
      for(int i = 0; i < ext_names.Length; ++i)
      {
        var ext_name = ext_names[i];
        var ext = curr_scope.ResolveSymbolByPath(ext_name.GetText());
        if(ext is InterfaceSymbol ifs)
        {
          if(ext == pass.iface_symb)
          {
            AddError(ext_name, "self inheritance is not allowed");
            return;
          }

          if(InheritsFrom(ifs, pass.iface_symb, new HashSet<InterfaceSymbol>()))
          {
            AddError(ext_name, "inheritance cycle is not allowed");
            return;
          }

          if(inherits.IndexOf(ifs) != -1)
          {
            AddError(ext_name, "interface is inherited already");
            return;
          }

          inherits.Add(ifs);
        }
        else
        {
          AddError(ext_name, "not a valid interface");
          return;
        }
      }

      if(inherits.Count > 0)
        pass.iface_symb.SetInherits(inherits);
    }
  }

  Namespace FindNamespaceInPasses(string full_path)
  {
    foreach (var p in passes)
    {
      if(p.ns != null && p.ns_full_path == full_path)
        return p.ns;
    }

    return null;
  }

  void Pass_OutlineClassDecl(ParserPass pass)
  {
    if(pass.class_ctx?.NAME() == null)
      return;

    LSP_AddSemanticToken(pass.class_ctx.CLASS(), SemanticToken.Keyword);
    LSP_AddSemanticToken(pass.class_ctx.NAME(), SemanticToken.Class);

    var name = pass.class_ctx.NAME().GetText();

    pass.class_symb = new ClassSymbolScript(Annotate(pass.class_ctx), name);
    if(!pass.scope.TryDefine(pass.class_symb, out SymbolError err))
    {
      AddError(pass.class_ctx.NAME(), err.Message);
      return;
    }

    LSP_SetSymbol(pass.class_ctx.NAME(), pass.class_symb);
    OutlineAttrs(pass.class_ctx, pass.class_symb);

    pass.class_ast = new AST_ClassDecl(pass.class_symb);

    //class members
    var seen_funcs = new Dictionary<string, int>();
    var class_members = pass.class_ctx.classMember();
    for(int i = 0; i < class_members.Length; ++i)
    {
      var cm = class_members[i];
      var fldd = cm.fldDeclare();
      if(fldd != null)
      {
        if(fldd.varDeclare()?.NAME() == null)
        {
          AddError(fldd, "incomplete parsing context");
          return;
        }

        var vd = fldd.varDeclare();

        if(vd.NAME().GetText() == "this")
        {
          AddError(vd.NAME(), "the keyword 'this' is reserved");
          return;
        }

        LSP_AddSemanticToken(vd.NAME(), SemanticToken.Variable, SemanticModifier.Definition);

        var fld_symb = new FieldSymbolScript(Annotate(vd), vd.NAME().GetText(), new ProxyType());

        var fld_attribs = fldd.fldAttribs();
        for(int f = 0; f < fld_attribs.Length; ++f)
        {
          var attr = fld_attribs[f];
          var attr_type = FieldAttrib.None;

          if(attr.STATIC() != null)
            attr_type = FieldAttrib.Static;

          if(fld_symb.attribs.HasFlag(attr_type))
            AddError(attr, "this attribute is set already");

          fld_symb.attribs |= attr_type;
        }

        if(pass.class_ctx.typeParams() != null && fld_symb.IsStatic())
          AddError(vd.NAME(), "static members of generic classes are not supported");

        if(!pass.class_symb.TryDefine(fld_symb, out SymbolError symb_err))
        {
          AddError(vd.NAME(), symb_err.Message);
          return;
        }

        LSP_SetSymbol(vd.NAME(), fld_symb);
        OutlineAttrs(fldd, fld_symb);
      }

      var fd = cm.funcDecl();
      if(fd != null)
      {
        if(fd.typeParams() != null)
          AddError(fd.typeParams(), "generic methods are not supported");

        if(pass.class_ctx.typeParams() != null && Array.Exists(fd.funcAttribs(), a => a.STATIC() != null))
          AddError(fd.NAME(), "static members of generic classes are not supported");

        if(fd.NAME().GetText() == "this")
        {
          AddError(fd.NAME(), "the keyword 'this' is reserved");
          return;
        }

        var func_symb = new FuncSymbolScript(
          Annotate(fd),
          new FuncSignature(),
          MethodName(fd, name)
        );

        var func_attribs = fd.funcAttribs();
        if(func_symb.name == ClassSymbol.CTOR_NAME)
        {
          if(fd.retType() != null)
            AddError(fd.retType(), "constructor can't have a return type, and a method can't be named like its class");
          if(func_attribs.Length > 0)
            AddError(func_attribs[0], "constructor can't have attributes");
          func_attribs = new bhlParser.FuncAttribsContext[0];
        }
        for(int f = 0; f < func_attribs.Length; ++f)
        {
          var attr = func_attribs[f];
          var attr_type = FuncAttrib.None;

          if(attr.CORO() != null)
          {
            attr_type = FuncAttrib.Coro;
            LSP_AddSemanticToken(attr.CORO(), SemanticToken.Keyword);
          }
          else if(attr.VIRTUAL() != null)
          {
            attr_type = FuncAttrib.Virtual;
            LSP_AddSemanticToken(attr.VIRTUAL(), SemanticToken.Keyword);
          }
          else if(attr.OVERRIDE() != null)
          {
            attr_type = FuncAttrib.Override;
            LSP_AddSemanticToken(attr.OVERRIDE(), SemanticToken.Keyword);
          }
          else if(attr.STATIC() != null)
          {
            attr_type = FuncAttrib.Static;
            LSP_AddSemanticToken(attr.STATIC(), SemanticToken.Keyword);
          }

          if(func_symb.attribs.HasFlag(attr_type))
            AddError(attr, "this attribute is set already");

          func_symb.attribs |= attr_type;
        }

        if(!func_symb.attribs.HasFlag(FuncAttrib.Static))
          func_symb.ReserveThisArgument(pass.class_symb);

        if(!pass.class_symb.TryDefine(func_symb, out SymbolError symb_err))
          AddError(fd.NAME(), symb_err.Message);

        //NOTE: a constructor's name is the class's, renaming one must rename the other
        LSP_SetSymbol(fd.NAME(), func_symb.name == ClassSymbol.CTOR_NAME ? pass.class_symb : func_symb);
        OutlineAttrs(fd, func_symb);

        var func_ast = new AST_FuncDecl(func_symb, fd.Stop.Line);
        pass.class_ast.AddChild(func_ast);
      }

      if(cm.classDecl() != null)
        AddPass(cm.classDecl(), pass.class_symb, pass.class_ast);
      else if(cm.enumDecl() != null)
        AddPass(cm.enumDecl(), pass.class_symb, pass.class_ast);
      else if(cm.interfaceDecl() != null)
        AddPass(cm.interfaceDecl(), pass.class_symb, pass.class_ast);
    }

    pass.ast.AddChild(pass.class_ast);
  }

  void Pass_ParseClassMembersTypes(ParserPass pass)
  {
    if(pass.class_symb == null)
      return;

    PushScope(pass.class_symb);
    type_params = pass.type_params;
    //NOTE: we want to prevent resolving of attributes and methods at this point
    //      since they might collide with types. For example:
    //      class Foo {
    //        a.A a <-- here attribute 'a' will prevent proper resolving of 'a.A' type
    //      }
    pass.class_symb._resolve_only_decl_members = true;

    //class members
    var seen_funcs = new Dictionary<string, int>();
    var class_members = pass.class_ctx.classMember();
    for(int i = 0; i < class_members.Length; ++i)
    {
      var cm = class_members[i];
      var fldd = cm.fldDeclare();
      if(fldd != null)
      {
        if(fldd.varDeclare()?.NAME() == null)
        {
          AddError(fldd, "incomplete parsing context");
          continue;
        }

        var vd = fldd.varDeclare();
        var fld_symb = (FieldSymbolScript)pass.class_symb.members.Find(vd.NAME().GetText());
        if(fld_symb == null)
          break;
        fld_symb.type = ParseType(vd.type());
      }

      var fd = cm.funcDecl();
      if(fd != null)
      {
        string fd_name = MethodName(fd, pass.class_symb.name);
        seen_funcs.TryGetValue(fd_name, out int fd_nth);
        seen_funcs[fd_name] = fd_nth + 1;

        var func_symb = NthFuncNamed(pass.class_symb.members.FindAll(fd_name), fd_nth);
        if(func_symb == null)
          break;

        var func_attribs = fd.funcAttribs();
        //NOTE: a constructor returns 'this', so 'new' is the instance followed by a method call
        func_symb.signature = IsCtor(func_symb)
          ? ParseFuncSignature(false, new ProxyType(pass.class_symb), fd.funcParams())
          : ParseFuncSignature(
          func_attribs.Length > 0 && func_attribs[0].CORO() != null,
          ParseType(fd.retType()),
          fd.funcParams()
        );

        var func_ast = pass.class_ast.FindFuncDecl(func_symb);
        ParseFuncParams(fd, func_ast);

        Annotate(fd).eval_type = func_symb.GetReturnType();
      }
    }

    pass.class_symb._resolve_only_decl_members = false;
    type_params = null;
    PopScope();
  }

  void Pass_AddClassExtensions(ParserPass pass)
  {
    if(pass.class_ctx?.NAME() == null)
      return;

    if(pass.class_ctx.extensions() != null)
    {
      var implements = new List<InterfaceSymbol>();
      ClassSymbol super_class = null;

      var ext_names = pass.class_ctx.extensions().nsName();
      for(int i = 0; i < ext_names.Length; ++i)
      {
        var ext_name = ext_names[i];

        LSP_AddSemanticToken(ext_name.dotName().NAME(), SemanticToken.Class);

        var ext = curr_scope.ResolveSymbolByPath(ext_name.GetText());
        if(ext is ClassSymbol cs)
        {
          if(ext == pass.class_symb)
          {
            AddError(ext_name, "self inheritance is not allowed");
            return;
          }

          if(InheritsFrom(cs, pass.class_symb))
          {
            AddError(ext_name, "inheritance cycle is not allowed");
            return;
          }

          if(pass.class_symb.type_params != null || (cs as ClassSymbolScript)?.type_params != null)
          {
            AddError(ext_name, "inheritance of generic classes is not supported");
            return;
          }

          if(super_class != null)
          {
            AddError(ext_name, "only one parent class is allowed");
            return;
          }

          if(cs is ClassSymbolNative)
          {
            AddError(ext_name, "extending native classes is not supported");
            return;
          }

          LSP_SetSymbol(ext_name.dotName().NAME(), cs);
          super_class = cs;
        }
        else if(ext is InterfaceSymbol ifs)
        {
          if(implements.IndexOf(ifs) != -1)
          {
            AddError(ext_name, "interface is implemented already");
            return;
          }

          if(ifs is InterfaceSymbolNative)
          {
            AddError(ext_name, "implementing native interfaces is not supported");
            return;
          }

          LSP_SetSymbol(ext_name.dotName().NAME(), ifs);
          implements.Add(ifs);
        }
        else
        {
          AddError(ext_name, "not a class or an interface");
          return;
        }
      }

      pass.class_symb.SetSuperClassAndInterfaces(super_class, implements);
    }
  }

  void Pass_SetupClass(ParserPass pass)
  {
    if(pass.class_symb == null)
      return;

    pass.class_symb.Setup();

    //NOTE: let's declare static class variables as module global variables
    //      so that they are properly initialized upon module loading
    for(int m = 0; m < pass.class_symb.members.Count; ++m)
    {
      if(pass.class_symb.members[m] is FieldSymbol fld && fld.attribs.HasFlag(FieldAttrib.Static))
        pass.class_ast.AddChild(new AST_VarDecl(fld, module.gvar_index.IndexOf(fld)));
    }
  }

  void Pass_ParseClassMethodsBlocks(ParserPass pass)
  {
    if(pass.class_symb == null || pass.class_ast == null)
      return;

    //class methods bodies
    var seen_bodies = new Dictionary<string, int>();
    var class_members = pass.class_ctx.classMember();
    for(int i = 0; i < class_members.Length; ++i)
    {
      var cm = class_members[i];
      var fd = cm.funcDecl();

      if(fd != null)
      {
        LSP_AddSemanticToken(fd.FUNC(), SemanticToken.Keyword);

        string fd_name = MethodName(fd, pass.class_symb.name);
        seen_bodies.TryGetValue(fd_name, out int fd_nth);
        seen_bodies[fd_name] = fd_nth + 1;

        var func_symb = (FuncSymbol)NthFuncNamed(pass.class_symb.members.FindAll(fd_name), fd_nth);
        if(func_symb == null)
          break;

        //NOTE: by this phase every signature in the class is parsed
        CheckSignatureIsFree(func_symb, fd.NAME());

        var func_ast = pass.class_ast.FindFuncDecl((FuncSymbolScript)func_symb);
        if(func_ast == null)
          throw new Exception("Method '" + func_symb.name + "' decl not found for class '" + pass.class_symb.name +
                              "'");

        PushScope(func_symb);
        type_params = pass.type_params;
        ParseFuncBlock(fd, fd.block(), fd.retType(), func_ast);
        type_params = null;
        PopScope();
      }
    }
  }

  void Pass_OutlineEnumDecl(ParserPass pass)
  {
    if(pass.enum_ctx == null)
      return;

    VisitEnumDecl(pass.enum_ctx);
  }

  void Pass_ParseGlobalVar(ParserPass pass)
  {
    if(pass.gvar_symb == null)
      return;

    var vd = pass.gvar_decl_ctx.varDeclare();

    //NOTE: we want to temprarily 'disable' the symbol so that it doesn't
    //      interfere with type lookups and invalid self assignments
    var subst_symbol = DisableVar(((Namespace)curr_scope).members, pass.gvar_symb);

    pass.gvar_symb.type = ParseType(vd.type());
    pass.gvar_symb.origin.parsed.eval_type = pass.gvar_symb.type.Get();

    PushAST((AST_Tree)pass.ast);

    var assign_exp = pass.gvar_assign_ctx;

    AST_Interim exp_ast = null;
    if(assign_exp != null)
    {
      var tp = ParseType(vd.type());

      exp_ast = new AST_Interim();
      PushAST(exp_ast);
      PushJsonType(tp.Get());
      bool ok = TryVisit(assign_exp);
      PopJsonType();
      PopAST();

      if(!ok)
        return;
    }

    AST_Tree ast = assign_exp != null
      ?
      new AST_VarWrite(vd.NAME().Symbol.Line, pass.gvar_symb, vd.NAME(), is_decl: true)
      : new AST_VarDecl(pass.gvar_symb, vd.NAME().Symbol.Line);

    if(exp_ast != null)
      PeekAST().AddChild(exp_ast);
    PeekAST().AddChild(ast);

    if(assign_exp != null)
      _types.CheckAssign(Annotate(vd.NAME()), Annotate(assign_exp), errors);

    PopAST();

    EnableVar(((Namespace)curr_scope).members, pass.gvar_symb, subst_symbol);
  }


}
}

#endif
