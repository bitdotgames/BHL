using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace bhl
{

public interface IUserBindings
{
  void Register(Types ts);
}

public class EmptyUserBindings : IUserBindings
{
  public void Register(Types ts)
  {
  }
}

//NOTE: fans out to N bindings, each Register()'d in the given order
public class CombinedUserBindings : IUserBindings
{
  //List instead of Enumerable to preserve the specified order
  readonly IList<IUserBindings> _bindings;

  public CombinedUserBindings(IList<IUserBindings> bindings)
  {
    _bindings = bindings;
  }

  public void Register(Types ts)
  {
    for(int i = 0; i < _bindings.Count; i++)
      _bindings[i].Register(ts);
  }
}

public class DllBindings : IUserBindings
{
  string dll_path;
  IUserBindings loaded;
  List<Type> userbindings_classes;

  public DllBindings(string dll_path)
  {
    this.dll_path = dll_path;
  }

  public void Register(Types ts)
  {
    EnsureLoaded();
    loaded.Register(ts);
  }

  void EnsureLoaded()
  {
    if(loaded != null)
      return;

    var assembly = LoadAssemblyFromDirOrFile(dll_path);

    userbindings_classes = BindingTypesIn(assembly).ToList();

    if(userbindings_classes.Count == 0)
      throw new Exception(
        $"IUserBindings instance not found in '{dll_path}'. " +
        "Make sure it implements IUserBindings and " +
        "was built against the same bhl_front.dll used by this tool " +
        "(e.g. not against bhl_runtime.dll, which defines its own distinct IUserBindings type)."
      );

    try
    {
      var instances = userbindings_classes
        .Select(t => (IUserBindings)Activator.CreateInstance(t))
        .ToList();

      loaded = new CombinedUserBindings(instances);
    }
    catch(Exception e)
    {
      throw new Exception($"Error while registering bindings from '{dll_path}'", e);
    }
  }

  static IEnumerable<Type> BindingTypesIn(System.Reflection.Assembly asm)
  {
    Type[] types;
    try { types = asm.GetTypes(); }
    catch(System.Reflection.ReflectionTypeLoadException e) { types = e.Types; }

    foreach(var type in types)
      if(type != null && !type.IsAbstract && !type.IsInterface && typeof(IUserBindings).IsAssignableFrom(type))
        yield return type;
  }

  //NOTE: .Net build target can be a directory which actually contains the target dll, e.g. bindings.dll/bindings.dll,
  //      this function takes this into consideration
  static System.Reflection.Assembly LoadAssemblyFromDirOrFile(string path)
  {
    return System.Reflection.Assembly.LoadFrom(
      Directory.Exists(path) ? path + "/" + Path.GetFileName(path) : path
    );
  }
}

public class ScriptedBindings : IUserBindings
{
  List<string> script_paths;
  string func_name;
  bool use_cache;
  string bytecode_file;
  string tmp_dir;

  public ScriptedBindings(
    List<string> script_paths,
    string func_name,
    bool use_cache = false,
    string bytecode_file = null,
    string tmp_dir = null
  )
  {
    this.script_paths = script_paths;
    this.func_name = func_name;
    this.use_cache = use_cache;
    this.bytecode_file = bytecode_file;
    this.tmp_dir = tmp_dir;
  }

  public void Register(Types ts)
  {
#if (BHL_PARSER || UNITY_EDITOR)
    //var sw = System.Diagnostics.Stopwatch.StartNew();
    //NOTE: run on a pool thread so none of CompileAndLoadVM's internal awaits capture
    //      the caller's SynchronizationContext (e.g. Unity's main thread) - otherwise
    //      GetResult() below blocks that very thread forever waiting for a continuation
    //      that was posted back onto it
    var vm = Task.Run(() => CompilationExecutor.CompileAndLoadVM(
      script_paths,
      use_cache: use_cache,
      bytecode_result_file: bytecode_file,
      tmp_dir: tmp_dir
    )).GetAwaiter().GetResult();
    if(vm == null)
      throw new Exception("Failed to initialize scripted bindings");
    //for quick debug
    //Console.WriteLine("Scripted bindings compiled in " + sw.Elapsed.TotalSeconds + " sec");

    //NOTE: any file that itself declares a top-level `func_name` gets it invoked
    foreach(var script_path in script_paths)
    {
      var module_name = Path.GetFileNameWithoutExtension(script_path);
      if(!vm.LoadModule(module_name, out var module))
        continue;

      //NOTE: module-local lookup only, so an import doesn't count as declaring it
      var sym = module.ns.members.Find(func_name);
      if(sym is FuncSymbolScript fss)
        vm.Execute(fss, Val.NewObj(ts, std.symbols.TypesSymbol));
    }
#else
    throw new NotImplementedException();
#endif
  }
}

}
