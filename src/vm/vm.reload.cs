using System;
using System.Collections.Generic;

namespace bhl
{

public class GlobalVarMigration
{
  public string name;
  //false if added/removed/type-changed - reset to the new module's own init value
  public bool migrated;
}

public class ReloadReport
{
  public string module_name;
  public List<GlobalVarMigration> globals = new List<GlobalVarMigration>();
  //loaded modules which import this one and hold its old types: to be reloaded as well
  public List<string> stale_importers = new List<string>();
}

public partial class VM : INamedResolver
{
  //NOTE: old module's frames/fibers keep running against it unaffected, since it's never
  //      mutated; only name-based resolution after this returns sees the new version.
  //      Call between ticks, never while this VM is mid-Tick().
  public ReloadReport Reload(Module new_module)
  {
    var old_module = FindModule(new_module.name);
    if(old_module == null)
      throw new Exception($"Module '{new_module.name}' is not loaded, use LoadModule() for the initial load");

    new_module.decl.AssignId();

    //NOTE: before it's registered: it throws if an import isn't loaded
    SetupDeclared(new_module);
    new_module.Setup(types, name => FindModule(name));

    try
    {
      Init_Phase1(new_module);
      ExecInitByteCode(new_module);
      Init_Phase3(new_module);
    }
    catch(Exception)
    {
      DiscardModule(new_module);
      throw;
    }

    var report = new ReloadReport() { module_name = new_module.name };
    MigrateGlobalVars(old_module, new_module, report);
    FindStaleImporters(old_module, new_module, report);

    modules.Remove(old_module.decl);

    return report;
  }

  //NOTE: a type of the new module is another object, whether it changed or not
  void FindStaleImporters(Module old_module, Module new_module, ReloadReport report)
  {
    bool has_types = false;
    old_module.decl.ns.ForAllLocalSymbols(
      s => has_types |= s is ClassSymbol || s is InterfaceSymbol || s is EnumSymbol,
      declared_only: true
    );
    if(!has_types)
      return;

    foreach(var kv in modules)
    {
      var m = kv.Value;
      if(m != old_module && m != new_module && m.decl.imports.Contains(new_module.name))
        report.stale_importers.Add(m.name);
    }
  }

  static void MigrateGlobalVars(Module old_module, Module new_module, ReloadReport report)
  {
    var old_index = old_module.decl.gvar_index;
    var new_index = new_module.decl.gvar_index;

    for(int i = 0; i < old_module.decl.local_gvars_num; ++i)
    {
      var old_sym = old_index[i];

      var entry = new GlobalVarMigration() { name = old_sym.name };
      report.globals.Add(entry);

      int ni = new_index.IndexOf(old_sym.name);
      if(ni == -1 || ni >= new_module.decl.local_gvars_num)
        continue;

      var new_sym = new_index[ni];
      if(!new_sym.type.Equals(old_sym.type))
        continue;

      ref var new_val = ref new_module.gvars.vals[ni];
      new_val.ReleaseData();

      ref var old_val = ref old_module.gvars.vals[i];
      old_val.RetainData();

      new_val = old_val;
      entry.migrated = true;
    }
  }

  //NOTE: funcs only, not automatic/cascading: an importer of a changed class must be reloaded as well.
  public void RelinkImports(string imported_module_name)
  {
    var fresh = FindModule(imported_module_name);
    if(fresh == null)
      throw new Exception($"Module '{imported_module_name}' is not loaded");

    foreach(var kv in modules)
    {
      var importer = kv.Value;
      if(importer == fresh)
        continue;

      importer.RelinkImport(fresh);
    }
  }

  //NOTE: retags `instance` to whatever is now the current class of that name and rebuilds
  //      its field storage, matching old fields to new ones by name+type (same idea as
  //      MigrateGlobalVars, per-instance). Methods aren't migrated since dispatch already
  //      reads them fresh off the (now updated) instance type on every call.
  //      Only updates this one `Val` - other copies referencing the same old instance
  //      elsewhere are unaffected. A no-op if the class wasn't reloaded.
  public void MigrateInstance(ref Val instance)
  {
    if(instance.type is not ClassSymbolScript old_class)
      return;

    if(ResolveReloaded(old_class) is not ClassSymbolScript new_class ||
       new_class == old_class)
      return;

    var old_vl = (ValList)instance.obj;

    var migrated = new Val();
    new_class.MakeInstance(this, ref migrated);
    var new_vl = (ValList)migrated.obj;

    for(int i = 0; i < new_class._fields.Length; ++i)
    {
      if(TryFindFieldValue(old_class, old_vl, new_class._fields[i], out var v))
        new_vl.ReplaceAt(i, v);
    }

    old_vl.Release();

    instance.SetObj(new_vl, new_class);
  }

  IType ResolveReloaded(IType type)
  {
    if(type is GenericClassSymbol gen)
    {
      var decl = (ResolveReloaded(gen.GetGenericDecl()) as ClassSymbolScript)?.GetGenericDecl();
      if(decl == null || decl.type_params.Count != gen.GetTypeArgs().Count)
        return null;

      var args = gen.GetTypeArgs().ConvertAll(arg => new ProxyType(ResolveReloaded(arg.Get()) ?? arg.Get()));
      var res = new GenericClassSymbol(decl, args);
      if(res.Equals(gen))
        return gen;
      res.Setup();
      return res;
    }
    return type is Symbol symb ? ResolveNamedByPath(symb.GetFullTypePath()) as IType : type;
  }

  static bool TryFindFieldValue(ClassSymbolScript old_class, ValList old_vl, VariableSymbol new_field, out Val value)
  {
    if(old_class.Resolve(new_field.name) is FieldSymbolScript old_field &&
       !old_field.IsStatic() &&
       old_field.type.Equals(new_field.type))
    {
      value = old_vl[old_field._slot_idx];
      return true;
    }

    value = default;
    return false;
  }
}

}
