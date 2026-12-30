using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl
{

public class ModulePath
{
  public string name;
  public string file_path;

  public ModulePath(string name, string file_path)
  {
    this.name = name;
    this.file_path = file_path;
  }
}

//NOTE: runtime container for a module; holds gvars and imported module refs.
//      Static/declared data (indices, bytecode, namespace) lives in ModuleDeclared.
public class Module : INamedResolver
{
  public ModuleDeclared decl;

  public string name => decl.name;
  public string file_path => decl.file_path;
  public List<string> imports => decl.imports;

  public Namespace ns => decl.ns;

  public ValStack gvars;

  //filled during runtime module setup procedure since
  //until this moment we don't know about other modules
  internal Module[] _imported;

  //what CallNative refers to, see CompiledModule.native_funcs
  internal FuncSymbolNative[] _natives;

  internal struct ImportedFunc
  {
    public Module module;
    public FuncSymbolScript symb;
  }

  //what Call refers to, see CompiledModule.imported_funcs
  internal ImportedFunc[] _imported_funcs;

  public Module(ModuleDeclared decl)
  {
    this.decl = decl;
    gvars = new ValStack(decl.total_gvars_num > 0 ?  decl.total_gvars_num : 1);
  }

  public static implicit operator Module(ModuleDeclared decl) => new Module(decl);

  public INamed ResolveNamedByPath(NamePath path)
  {
    return ns.ResolveSymbolByPath(path);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal void ClearGlobalVars()
  {
    gvars.ClearAndRelease();
  }

  public void Setup(Types types, Func<string, Module> import2module)
  {
    _imported = new Module[decl.imports.Count];

    for(int i = 0; i < decl.imports.Count; ++i)
    {
      var imported = import2module(decl.imports[i]);
      if(imported == null)
        throw new Exception("Module '" + decl.imports[i] + "' not found");

      _imported[i] = imported;
    }

    var native_funcs = decl.compiled.native_funcs;
    _natives = new FuncSymbolNative[native_funcs.Count];
    for(int i = 0; i < _natives.Length; ++i)
    {
      var nf = native_funcs[i];
      var mod = nf.module_idx == 0 ? types.module : _imported[nf.module_idx - 1].decl;
      if(nf.func_idx >= mod.nfunc_index.Count)
        throw new Exception("Module '" + name + "' was compiled against other native bindings: no function #" + nf.func_idx + " in module '" + mod.name + "'");
      _natives[i] = mod.nfunc_index[nf.func_idx];
    }

    //NOTE: imported modules must have their declared part set up by now
    var imported_funcs = decl.compiled.imported_funcs;
    _imported_funcs = new ImportedFunc[imported_funcs.Count];
    for(int i = 0; i < _imported_funcs.Length; ++i)
    {
      var mod = _imported[imported_funcs[i].import_idx];
      //NOTE: none if the import is still of an older version: RelinkImport finds it once that is reloaded
      _imported_funcs[i] = new ImportedFunc { module = mod, symb = imported_funcs[i].Find(mod.decl) };
    }
  }

  internal Exception MakeNotLinkedError(int imported_idx)
  {
    return new Exception("Module '" + name + "' calls a function which module '" + _imported_funcs[imported_idx].module.name +
      "' doesn't have: it was compiled against another version of it, which must be reloaded and relinked");
  }

  //NOTE: a function which is gone or takes other arguments stays the old one, until this module is reloaded as well
  internal void RelinkImport(Module fresh)
  {
    int import_idx = decl.imports.IndexOf(fresh.name);
    if(import_idx == -1)
      return;
    _imported[import_idx] = fresh;

    var imported_funcs = decl.compiled.imported_funcs;
    for(int i = 0; i < _imported_funcs.Length; ++i)
    {
      if(imported_funcs[i].import_idx == import_idx && imported_funcs[i].Find(fresh.decl) is FuncSymbolScript symb)
        _imported_funcs[i] = new ImportedFunc { module = fresh, symb = symb };
    }
  }

  public void ImportGlobalVars()
  {
    int gvars_offset = decl.local_gvars_num;

    for(int i = 0; i < _imported.Length; ++i)
    {
      var imported = _imported[i];
      //NOTE: taking only local imported module's gvars
      for(int g = 0; g < imported.decl.local_gvars_num; ++g)
      {
        ref var imp_gvar = ref imported.gvars.vals[g];
        imp_gvar._refc?.Retain();
        gvars.Reserve(gvars_offset);
        gvars.vals[gvars_offset] = imp_gvar;
        ++gvars_offset;
      }
    }
    gvars.sp = gvars_offset;
  }

}

}
