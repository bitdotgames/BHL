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

//NOTE: how an IUserBindings class declares its (name, version) so BindingsRegistry can
//      discover it by reflection - see BindingsRegistry
[AttributeUsage(AttributeTargets.Class)]
public class BhlBindingAttribute : Attribute
{
  public readonly string Name;
  public readonly string Version;

  public BhlBindingAttribute(string name, string version)
  {
    Name = name;
    Version = version;
  }
}

public class EmptyUserBindings : IUserBindings
{
  public void Register(Types ts)
  {
  }
}

//NOTE: carries a bindings instance together with its own discovered (name, version)
//      declarations, so the two never have to travel as separate out-param/field pairs
//      through CompileConf etc. - see ProjectConf.LoadBindings
public class UserBindingsWithInfo : IUserBindings
{
  public readonly IUserBindings bindings;
  public readonly List<(string name, string version)> info;

  public UserBindingsWithInfo(IUserBindings bindings, List<(string name, string version)> info)
  {
    this.bindings = bindings;
    this.info = info;
  }

  public void Register(Types ts)
  {
    bindings.Register(ts);
  }
}

//NOTE: implementations are discovered by reflection (any IUserBindings with a [BhlBinding]
//      attribute) instead of self-registering via a hook - a hook's firing order isn't
//      guaranteed (caused a real "prelude missing" bootstrap race on Android), while
//      reflection needs none: whatever calls in here already has its own assembly loaded.
//      Every IUserBindings class MUST be preserved from IL2CPP/Mono stripping (nothing
//      references it directly anymore) - see PreludeBindings for the '#if UNITY_5_3_OR_NEWER
//      [UnityEngine.Scripting.Preserve] #endif' pattern.
public static class BindingsRegistry
{
  //NOTE: Types()'s own constructor always attaches this one directly (see PreludeBindings)
  //      so it must be excluded from "attach everything" helpers like CreateCombined()
  public const string PreludeName = "prelude";

  //NOTE: cached after first scan - a full Editor domain scan isn't cheap, and deferring it
  //      is safe since anything calling in here already has its own assembly loaded.
  //      Lazy<T> (not a plain ??=) so concurrent compile workers racing the first access
  //      don't each pay for a redundant scan
  static readonly Lazy<Dictionary<string, (Type type, string version)>> _all = new Lazy<Dictionary<string, (Type type, string version)>>(Scan);
  static Dictionary<string, (Type type, string version)> All => _all.Value;

  static Dictionary<string, (Type type, string version)> Scan()
  {
    var result = new Dictionary<string, (Type type, string version)>();

    foreach(var type in AllBindingTypes())
    {
      var attr = (BhlBindingAttribute)Attribute.GetCustomAttribute(type, typeof(BhlBindingAttribute));
      if(attr == null)
        continue;

      if(string.IsNullOrEmpty(attr.Name))
        throw new Exception($"{type} has a [BhlBinding] attribute with an empty name");
      if(!System.Version.TryParse(VersionCore(attr.Version), out _))
        throw new Exception($"Bindings '{attr.Name}' version '{attr.Version}' is not a valid version (expected 'X.Y.Z' or 'X.Y.Z-tag')");

      //NOTE: compares by FullName not Type reference - a domain-reload-free script recompile
      //      can hand us a different Type object for the same class, unlike a real collision
      if(result.TryGetValue(attr.Name, out var existing) && existing.type.FullName != type.FullName)
        throw new Exception(
          $"Bindings '{attr.Name}' found on both {existing.type.FullName} and {type.FullName} - " +
          "names must be unique"
        );

      result[attr.Name] = (type, attr.Version);
    }

    return result;
  }

  //NOTE: unfiltered by [BhlBinding] - GetForAssembly needs that too (a dll built before it existed)
  static IEnumerable<Type> BindingTypesIn(System.Reflection.Assembly asm)
  {
    Type[] types;
    try { types = asm.GetTypes(); }
    catch(System.Reflection.ReflectionTypeLoadException e) { types = e.Types; }
    catch(Exception) { types = null; }

    if(types == null)
      yield break;

    foreach(var type in types)
      if(type != null && !type.IsAbstract && !type.IsInterface && typeof(IUserBindings).IsAssignableFrom(type))
        yield return type;
  }

  static IEnumerable<Type> AllBindingTypes()
  {
    foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
    {
      if(!MayDeclareBindings(asm))
        continue;

      foreach(var type in BindingTypesIn(asm))
        yield return type;
    }
  }

  //NOTE: GetTypes() is the expensive part - it materializes every type in the assembly, and
  //      under IL2CPP that metadata is initialized from global-metadata.dat and never released
  //      (no class or assembly unloading), so walking everything turns a lazy design into "all
  //      of it, resident forever". Implementing IUserBindings requires a *direct* reference to
  //      the assembly declaring it, so the assembly reference table - which costs no type
  //      loading to read - rules out everything else. Anything we can't inspect is scanned,
  //      keeping a runtime that doesn't support this no worse than before
  static bool MayDeclareBindings(System.Reflection.Assembly asm)
  {
    var self = typeof(IUserBindings).Assembly;
    if(asm == self)
      return true;

    try
    {
      string name = self.GetName().Name;
      foreach(var r in asm.GetReferencedAssemblies())
        if(r.Name == name)
          return true;

      return false;
    }
    catch(Exception)
    {
      return true;
    }
  }

  public static bool IsRegistered(string name)
  {
    return All.ContainsKey(name);
  }

  public static IEnumerable<Type> GetAll()
  {
    return All.Values.Select(e => e.type);
  }

  //NOTE: not cached, unlike All - a caller passing in a just-loaded assembly (e.g.
  //      DllBindings, right after Assembly.LoadFrom) needs it reflected fresh. Reflects that
  //      assembly alone: the caller already has it, so there's nothing to search the domain
  //      for, and it's honoured even if it never landed in AppDomain.CurrentDomain
  public static IEnumerable<Type> GetForAssembly(System.Reflection.Assembly assembly)
  {
    return BindingTypesIn(assembly);
  }

  //NOTE: a name with nothing found under it is skipped, not an error
  public static IEnumerable<Type> GetByNames(IEnumerable<string> names)
  {
    foreach(var name in names)
      if(All.TryGetValue(name, out var e))
        yield return e.type;
  }

  //NOTE: instantiates and fans out to everything discovered - for a driver with no
  //      compile-time knowledge of which bindings classes exist (e.g. a Unity Editor
  //      integration), unlike EnsureRequiredBindings' name-filtered lookup. Excludes
  //      prelude, since every Types() already attaches that one itself
  public static IUserBindings CreateCombined()
  {
    return new CombinedUserBindings(
      All.Where(kv => kv.Key != PreludeName)
        .Select(kv => (IUserBindings)Activator.CreateInstance(kv.Value.type))
        .ToList()
    );
  }

  //NOTE: falls back to running Register() on a scratch Types() only for entries with no
  //      registry entry - e.g. a custom IUserBindings that calls Types.RegisterBindingsVersion
  //      directly instead of carrying a [BhlBinding] attribute (DllBindings/ScriptedBindings
  //      have their own faster discovery - see DiscoverDeclaredBindings in proj_conf.cs)
  public static bool TryGetVersion(string name, IUserBindings bindings, out string version)
  {
    if(All.TryGetValue(name, out var match))
    {
      version = match.version;
      return true;
    }

    var scratch = new Types();
    bindings.Register(scratch);

    if(All.TryGetValue(name, out match))
    {
      version = match.version;
      return true;
    }

    return scratch.TryGetBindingsVersion(name, out version);
  }

  //NOTE: kept for one release so a host doesn't have to move in lockstep with the rename
  [System.Obsolete("Renamed to EnsureRequiredBindings")]
  public static void RegisterRequiredBindings(Types ts, ModuleLoader loader)
  {
    EnsureRequiredBindings(ts, loader);
  }

  //NOTE: makes sure `ts` carries everything the bytecode declares as required. Anything the
  //      caller already attached itself - via Types.RegisterBindings - is only version checked,
  //      so a host that registers all of its bindings explicitly never reaches the registry and
  //      never pays for its scan. Only what's left over is looked up by name and instantiated,
  //      which keeps editor and tooling drivers working without any registration code
  public static void EnsureRequiredBindings(Types ts, ModuleLoader loader)
  {
    foreach(var (name, required_version) in loader.RequiredBindings)
    {
      if(ts.TryGetBindingsVersion(name, out var registered_version))
      {
        CheckVersion(name, registered_version, required_version);
        continue;
      }

      if(!All.TryGetValue(name, out var match))
        throw new Exception(
          $"Required bindings '{name}' not found - neither registered on Types " +
          $"(see Types.RegisterBindings) nor discoverable as an IUserBindings declared " +
          $"under that name (renamed? assembly not loaded?)"
        );

      CheckVersion(name, match.version, required_version);

      RegisterForType(ts, name);
    }

    CheckRegistrationOrder(ts, loader);
  }

  //NOTE: a native symbol's index into its module is its registration position, and that index
  //      is what the bytecode carries - so bindings registering in a different order than they
  //      did at compile time makes a call land on a different function, silently. The bytecode
  //      records the order it was built with; this is where the two are compared
  static void CheckRegistrationOrder(Types ts, ModuleLoader loader)
  {
    var expected = loader.RequiredBindings.Select(r => r.name).ToList();
    if(expected.Count < 2)
      return;

    var wanted = new HashSet<string>(expected);
    var actual = ts.BindingsOrder.Where(n => wanted.Contains(n)).ToList();

    for(int i = 0; i < expected.Count && i < actual.Count; ++i)
    {
      if(expected[i] == actual[i])
        continue;

      throw new Exception(
        $"Bindings registered in a different order than the bytecode was built with: " +
        $"expected {string.Join(", ", expected)}, got {string.Join(", ", actual)} - " +
        "native function indices depend on it, so the order a binding's Register() is called " +
        "in must match the order of the 'bindings' entries in bhl.proj"
      );
    }
  }

  static void CheckVersion(string name, string available, string required)
  {
    if(!IsVersionCompatible(available, required))
      throw new Exception(
        $"Bindings '{name}' version incompatible: required {required}, " +
        $"but {available} is registered"
      );
  }

  //NOTE: instantiates a discovered entry, injects its version into `ts`, and runs its
  //      Register() - no version-compatibility check, unlike EnsureRequiredBindings.
  //      For entries that are unconditionally needed (e.g. Types()'s own prelude) rather
  //      than checked against a compiled .bhc's required version
  public static void RegisterForType(Types ts, string name)
  {
    if(!All.TryGetValue(name, out var match))
      throw new Exception($"Bindings '{name}' not found - no IUserBindings declared under that name");

    var instance = (IUserBindings)Activator.CreateInstance(match.type);
    ts.RegisterBindingsVersion(name, match.version);
    instance.Register(ts);
  }

  //NOTE: a pre-release tag (the "-beta1" in "3.1.0-beta1") opts out of semver ranges -
  //      it must match the required string exactly, since pre-releases carry no
  //      compatibility guarantee even against themselves. Only plain "X.Y.Z" versions
  //      get the usual "same major, registered >= required" check
  static bool IsVersionCompatible(string available, string required)
  {
    if(HasPrereleaseTag(available) || HasPrereleaseTag(required))
      return available == required;

    var a = System.Version.Parse(available);
    var r = System.Version.Parse(required);
    if(a.Major != r.Major)
      return false;
    if(a.Minor != r.Minor)
      return a.Minor > r.Minor;
    return a.Build >= r.Build;
  }

  static bool HasPrereleaseTag(string version)
  {
    return version.Contains('-');
  }

  static string VersionCore(string version)
  {
    int dash = version.IndexOf('-');
    return dash < 0 ? version : version.Substring(0, dash);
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

//NOTE: references an already discovered IUserBindings by name, see ProjectConf.LoadBindingsEntry
public class RegistryBindings : IUserBindings
{
  public readonly string name;

  public RegistryBindings(string name)
  {
    this.name = name;
  }

  public void Register(Types ts) => BindingsRegistry.RegisterForType(ts, name);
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

  //NOTE: (name, version) per class's own [BhlBinding] attribute - a dll can have more than
  //      one. Classes with no attribute (built before [BhlBinding] existed) declare nothing
  public IEnumerable<(string name, string version)> GetDeclaredBindings()
  {
    EnsureLoaded();

    foreach(var t in userbindings_classes)
    {
      var attr = (BhlBindingAttribute)Attribute.GetCustomAttribute(t, typeof(BhlBindingAttribute));
      if(attr != null)
        yield return (attr.Name, attr.Version);
    }
  }

  void EnsureLoaded()
  {
    if(loaded != null)
      return;

    var assembly = LoadAssemblyFromDirOrFile(dll_path);

    //NOTE: GetForAssembly finds every IUserBindings type in the assembly regardless of
    //      whether it carries [BhlBinding] - covers dlls built before that attribute existed
    userbindings_classes = BindingsRegistry.GetForAssembly(assembly).ToList();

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

  //NOTE: cheaper mirror of Register() - looks for the optional 'BindingInfo' function
  //      instead of running the real 'RegisterBindings', so discovering a scripted
  //      binding's (name, version) doesn't require defining all its classes/functions
  public IEnumerable<(string name, string version)> GetDeclaredBindings()
  {
#if (BHL_PARSER || UNITY_EDITOR)
    //NOTE: see the matching comment in Register() above
    var vm = Task.Run(() => CompilationExecutor.CompileAndLoadVM(
      script_paths,
      use_cache: use_cache,
      bytecode_result_file: bytecode_file,
      tmp_dir: tmp_dir
    )).GetAwaiter().GetResult();
    if(vm == null)
      throw new Exception("Failed to initialize scripted bindings");

    foreach(var script_path in script_paths)
    {
      var module_name = Path.GetFileNameWithoutExtension(script_path);
      if(!vm.LoadModule(module_name, out var module))
        continue;

      var sym = module.ns.members.Find(ProjectConf.DefaultBindingsInfoScriptName);
      if(sym is FuncSymbolScript fss)
      {
        var stack = vm.Execute(fss);
        string name = stack.Pop();
        string version = stack.Pop();
        yield return (name, version);
      }
    }
#else
    throw new NotImplementedException();
#endif
  }
}


}
