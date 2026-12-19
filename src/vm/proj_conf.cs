using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;


namespace bhl
{

//NOTE: what Setup() makes of the bindings_* fields
public class BindingsEntryConf
{
  //NOTE: 1) if there are .bhl scripts they will be built into `dll` (if it's present)
  //      2) .cs sources are read without compiling them (see CsSourceBindings) unless `dll`
  //         is set: then they are built into it
  public List<string> sources = new List<string>();

  //NOTE: 1) in case of .bhl bindings it's assumed to have a .bhc extension
  //      2) in case of .cs sources it opts in to building them into a dll; this can be a
  //         directory path as well containing an actual dll (e.g. bindings.dll/bindings.dll)
  public string dll = "";

  //NOTE: if true, `dll` is never auto-rebuilt from `sources` during a normal compile -
  //      only an explicit '--bindings-only' (or BHL_REBUILD) rebuilds it. Useful when
  //      `dll` is a prebuilt artifact committed to the repo: `sources` can still be listed
  //      for documentation/manual rebuilds without risking an unwanted rebuild of the
  //      committed dll (e.g. on a fresh checkout where tmp_dir's cache doesn't exist yet)
  public bool manual_build = false;
}

//NOTE: split from postproc-only fields/methods in src/front/proj_conf.postproc.cs so
//      this part stays compiler-independent and compiles into bhl_runtime too
public partial class ProjectConf
{
  const string FILE_NAME = "bhl.proj";

  public static ProjectConf ReadFromFile(string file_path)
  {
    var proj = JsonConvert.DeserializeObject<ProjectConf>(File.ReadAllText(file_path));
    proj.proj_file = file_path;
    proj.Setup();
    return proj;
  }

  public static void WriteToFile(ProjectConf proj, string file_path)
  {
    File.WriteAllText(file_path, JsonConvert.SerializeObject(proj));
  }

  public static ProjectConf TryReadFromDir(string dir_path)
  {
    string proj_file = dir_path + "/" + FILE_NAME;
    if(!File.Exists(proj_file))
      return null;
    return ReadFromFile(proj_file);
  }

  public ModuleBinaryFormat module_fmt = ModuleBinaryFormat.FMT_LZ4;
  //NOTE: only used when module_fmt is FMT_LZ4_CHUNKED - modules are
  //      accumulated into a chunk up to roughly this many bytes before
  //      it's LZ4-compressed as a whole and a new chunk is started
  public int lz4_chunk_size = 128 * 1024;

  public List<string> inc_dirs = new List<string>();
  [JsonIgnore] public IncludePath inc_path = new IncludePath();

  public List<string> src_dirs = new List<string>();

  //NOTE: a library declares its own name here, and every module it contributes is then named
  //      '<name>/<path under its dirs>' regardless of how the including project spelled its
  //      inc_dirs - identity belongs to the library, not to who includes it. Only meaningful on a bhl.proj pulled in through 'includes'
  public string name = "";

  //NOTE: paths to other bhl.proj files whose src_dirs/bindings/inc_dirs get folded in (see
  //      ExpandIncludes) - a non-empty 'defines' on one of them is rejected, everything else is ignored
  public List<string> includes = new List<string>();

  public List<string> defines = new List<string>();

  public string result_file = "";
  public string tmp_dir = "";
  public string error_file = "";
  public bool use_cache = true;
  public int verbosity = 1;
  //NOTE: 0 (or unset) means auto - see Setup()
  public int max_threads = 0;
  public bool deterministic = true;

  public const string DefaultBindingsScriptName = "RegisterBindings";

  [JsonIgnore] public string proj_file = "";

  //NOTE: canonical paths of every bhl.proj folded in via 'includes' (recursively) - lets a
  //      caller (e.g. the LSP's file watcher) tell it apart from an unrelated bhl.proj
  [JsonIgnore] public HashSet<string> included_files = new HashSet<string>();

  //NOTE: non-fatal issues found while loading this bhl.proj (e.g. an unresolved wildcard
  //      include) - collected instead of printed on the spot, so each caller (CLI vs. LSP)
  //      can report them through whatever's appropriate there rather than a bare
  //      Console.Error write happening as a side effect of just loading a bhl.proj
  [JsonIgnore] public List<string> warnings = new List<string>();

  //NOTE: at most one entry, made of the fields below by Setup()
  [JsonIgnore] public List<BindingsEntryConf> bindings = new List<BindingsEntryConf>();

  [JsonProperty("bindings")]
  JToken bindings_removed
  {
    set { throw new Exception("bhl.proj: named 'bindings' entries are no longer supported, use 'bindings_sources' (one entry class registers everything)"); }
  }

  public List<string> bindings_sources = new List<string>();
  public string bindings_dll = "";
  public bool bindings_manual_build = false;

  //NOTE: the files a compiled module depends on through its bindings. A sources-only entry
  //      has no dll to watch, yet its symbols are what the modules were compiled against, so
  //      leaving them out caches every module against symbols that may no longer exist
  public IEnumerable<string> CollectBindingsFileDeps()
  {
    foreach(var b in bindings)
    {
      if(File.Exists(b.dll))
        yield return b.dll;

      //NOTE: a source may be a glob ('autobind/*.cs'), as LoadBindingsEntry expands it - not a file to check as is
      foreach(var pattern in b.sources)
        foreach(var src in BuildUtils.Glob(pattern))
          if(File.Exists(src))
            yield return src;
    }
  }

  //NOTE: which library contributed a given src_dir/inc_dir entry, filled by ExpandIncludes.
  //      Keyed by the entry exactly as stored, so Setup() can carry it onto inc_path
  [JsonIgnore] public Dictionary<string, string> dir2prefix = new Dictionary<string, string>();

  //NOTE: declared library name -> the bhl.proj that declared it, to catch two claiming one name
  [JsonIgnore] public Dictionary<string, string> prefix2proj = new Dictionary<string, string>();

  string PrefixForDir(string dir)
  {
    return dir2prefix.TryGetValue(dir, out var prefix) ? prefix : "";
  }

  //NOTE: filled by Setup() from the '!' prefixed src_dirs entries
  [JsonIgnore]
  public List<string> excluded_src_dirs = new List<string>();

  public bool IsExcludedDir(string dir)
  {
    if(excluded_src_dirs.Count == 0)
      return false;

    string norm = BuildUtils.NormalizeFilePath(dir);
    for(int i = 0; i < excluded_src_dirs.Count; ++i)
      if(norm == excluded_src_dirs[i])
        return true;

    return false;
  }

  //NOTE: the single place the project's .bhl files are discovered, so the compiler and the LSP
  //      can't end up disagreeing about what belongs to the project
  public void CollectSourceFiles(List<string> files)
  {
    var seen = new HashSet<string>();
    foreach(var src_dir in src_dirs)
      CollectSourceFiles(src_dir, files, seen);
  }

  public void CollectSourceFiles(string dir, List<string> files)
  {
    CollectSourceFiles(dir, files, new HashSet<string>());
  }

  void CollectSourceFiles(string dir, List<string> files, HashSet<string> seen)
  {
    if(IsExcludedDir(dir))
      return;

    foreach(var file in Directory.EnumerateFiles(dir, "*.bhl"))
    {
      //NOTE: src_dirs may overlap - directly, or after 'includes' folded in another project's
      //      dirs - and the same file handed in twice is reported as a module ambiguous with
      //      itself by the compiler, and throws on a duplicate key in the LSP's index
      string norm = BuildUtils.NormalizeFilePath(file);
      if(seen.Add(norm))
        files.Add(norm);
    }

    foreach(var sub in Directory.EnumerateDirectories(dir))
      CollectSourceFiles(sub, files, seen);
  }

  public void Setup()
  {
    if(max_threads <= 0)
      max_threads = Environment.ProcessorCount;

    ExpandIncludes(this, proj_file, new HashSet<string>(), included_files);

    if(bindings_sources.Count > 0 || !string.IsNullOrEmpty(bindings_dll))
    {
      bindings.Clear();
      bindings.Add(new BindingsEntryConf { sources = new List<string>(bindings_sources), dll = bindings_dll, manual_build = bindings_manual_build });
    }

    //NOTE: stable per bhl.proj (hashed from its own path), so repeated runs reuse the
    //      same scratch space instead of each caller having to invent/manage their own
    if(string.IsNullOrEmpty(tmp_dir))
      tmp_dir = DefaultProjectTempDir(proj_file);
    tmp_dir = NormalizePath(proj_file, tmp_dir);

    foreach(var b in bindings)
    {
      for(int i = 0; i < b.sources.Count; ++i)
        b.sources[i] = NormalizePath(proj_file, b.sources[i]);

      //NOTE: no explicit build target - park one under tmp_dir instead. Not for .cs sources: without
      //      an explicit dll they are read as is (see CsSourceBindings)
      if(string.IsNullOrEmpty(b.dll) && b.sources.Count > 0 && !HasCsSources(b))
        b.dll = AutoBindingsDllPath(b);
      else
        b.dll = NormalizePath(proj_file, b.dll);
    }

    //NOTE: keep the fields normalized/in sync too, for anyone reading them directly
    if(bindings.Count > 0)
    {
      bindings_sources = bindings[0].sources;
      bindings_dll = bindings[0].dll;
      bindings_manual_build = bindings[0].manual_build;
    }

    SetupPostproc();

    for(int i = 0; i < inc_dirs.Count; ++i)
    {
      string prefix = PrefixForDir(inc_dirs[i]);
      inc_dirs[i] = NormalizePath(proj_file, inc_dirs[i]);
      inc_path.Add(inc_dirs[i], prefix);
    }

    //NOTE: wildcard-expanded (e.g. a UPM package's version-suffixed PackageCache path),
    //      same as bindings' `sources` - see BuildUtils.Glob. A '!' prefixed entry excludes a
    //      subtree instead of adding one: the walk doesn't descend into it, which is the whole
    //      point - assets interleaved with sources otherwise get rescanned on every build
    var expanded_src_dirs = new List<string>();
    var expanded_prefixes = new Dictionary<string, string>();
    excluded_src_dirs = new List<string>();
    foreach(var src_dir in src_dirs)
    {
      bool excluding = src_dir.StartsWith("!");

      string pattern = NormalizePath(proj_file, excluding ? src_dir.Substring(1) : src_dir);
      var matched = BuildUtils.Glob(pattern, dirs_only: true).Where(Directory.Exists).ToList();

      if(excluding)
      {
        if(matched.Count == 0)
          warnings.Add($"excluded source dir '{src_dir}' matches nothing");

        foreach(var dir in matched)
          excluded_src_dirs.Add(BuildUtils.NormalizeFilePath(dir));
      }
      else
      {
        //NOTE: a wildcard matching nothing is normal (e.g. an unversioned package dir), a
        //      literal path that isn't there is a typo - and silently building without
        //      whatever it held is worse than saying so
        if(matched.Count == 0 && pattern.IndexOf('*') == -1)
          warnings.Add($"source dir '{src_dir}' does not exist");

        //NOTE: a wildcard entry contributed by a library expands into several dirs, each of
        //      which still belongs to that library
        string prefix = PrefixForDir(src_dir);
        foreach(var dir in matched)
          if(prefix.Length > 0)
            expanded_prefixes[dir] = prefix;

        expanded_src_dirs.AddRange(matched);
      }
    }
    src_dirs = expanded_src_dirs;

    if(inc_dirs.Count == 0)
    {
      foreach(var src_dir in src_dirs)
        inc_path.Add(src_dir, expanded_prefixes.TryGetValue(src_dir, out var p) ? p : "");
    }
    else
    {
      //NOTE: a named library's dirs are always on the include path - its modules have to be
      //      addressable by its name no matter how the including project spelled its inc_dirs,
      //      which is the whole point of the library declaring a name
      foreach(var src_dir in src_dirs)
        if(expanded_prefixes.TryGetValue(src_dir, out var p))
          inc_path.Add(src_dir, p);
    }

    result_file = NormalizePath(proj_file, result_file);

    if(string.IsNullOrEmpty(error_file))
      error_file = Path.Combine(tmp_dir, "bhl.error");
    error_file = NormalizePath(proj_file, error_file);
  }

  //NOTE: implemented in proj_conf.postproc.cs when present, no-op otherwise
  partial void SetupPostproc();

  //NOTE: implemented in proj_conf.postproc.cs when present, no-op otherwise - rejects
  //      postproc_* fields on an included proj (called from ExpandIncludes below), same
  //      treatment as 'defines' and the legacy bindings_* fields
  partial void CheckNoPostproc(string included_file);

  public static string NormalizePath(string proj_file, string file_path)
  {
    if(Path.IsPathRooted(file_path))
      return BuildUtils.NormalizeFilePath(file_path);

    if(!string.IsNullOrEmpty(proj_file) && !string.IsNullOrEmpty(file_path) && file_path[0] == '.')
      return BuildUtils.NormalizeFilePath(Path.Combine(Path.GetDirectoryName(proj_file), file_path));

    return file_path;
  }

  //NOTE: recursively folds each included bhl.proj into 'proj'. 'visiting' is the current
  //      chain (cycle detection); 'already_included' is 'proj.included_files' itself, so a
  //      diamond-shaped include graph is folded in only once
  static void ExpandIncludes(ProjectConf proj, string anchor_file, HashSet<string> visiting, HashSet<string> already_included)
  {
    if(proj.includes.Count == 0)
      return;

    var patterns = proj.includes;
    proj.includes = new List<string>();

    foreach(var pattern_raw in patterns)
    {
      string pattern = NormalizePath(anchor_file, pattern_raw);
      var matches = BuildUtils.Glob(pattern).Where(File.Exists).ToList();

      if(matches.Count == 0)
      {
        //NOTE: a wildcard include is allowed to match nothing (e.g. an optional plugin
        //      bhl.proj that isn't present in this checkout) - only a literal path is a
        //      hard error, since that's almost certainly a typo/missing file
        if(pattern.IndexOf('*') != -1)
        {
          proj.warnings.Add($"{anchor_file}: include '{pattern_raw}' did not match any existing file, skipped");
          continue;
        }

        throw new Exception($"Include '{pattern_raw}' did not match any existing file");
      }
      if(matches.Count > 1)
        throw new Exception($"Include '{pattern_raw}' matched more than one file: {string.Join(", ", matches)}");

      string included_file = matches[0];
      string canon = BuildUtils.NormalizeFilePath(included_file);
      if(!visiting.Add(canon))
        throw new Exception($"Include cycle detected at '{included_file}'");

      if(already_included.Add(canon))
      {
        var included = JsonConvert.DeserializeObject<ProjectConf>(File.ReadAllText(included_file)) ?? new ProjectConf();
        ExpandIncludes(included, included_file, visiting, already_included);
        proj.warnings.AddRange(included.warnings);

        if(included.defines.Count > 0)
          throw new Exception(
            $"Included bhl.proj '{included_file}' must not declare 'defines' - " +
            "defines only apply to the including project"
          );

        //NOTE: a dll is the build output of one project - two claiming one would be ambiguous,
        //      and the root's own Setup() never reads an included one, so it's rejected
        if(!string.IsNullOrEmpty(included.bindings_dll) || included.bindings_manual_build)
          throw new Exception(
            $"Included bhl.proj '{included_file}' must not use 'bindings_dll'/" +
            "'bindings_manual_build' - only its 'bindings_sources' join the including project"
          );

        //NOTE: the bindings_sources of an included file join the including project's ones: they're
        //      read together, with one IUserBindings entry point
        foreach(var src in included.bindings_sources)
          proj.bindings_sources.Add(NormalizePath(included_file, src));

        included.CheckNoPostproc(included_file);

        //NOTE: a named library's src_dirs are already on the include path under its name, so
        //      its inc_dirs are redundant - and harmful: they'd carry its name onto whatever
        //      they cover, including the including project's own files, and their mere
        //      presence suppresses that project's src_dirs fallback, leaving it unable to
        //      import its own modules
        if(!string.IsNullOrEmpty(included.name) && included.inc_dirs.Count > 0)
          throw new Exception(
            $"Included bhl.proj '{included_file}' declares both 'name' and 'inc_dirs' - " +
            "a named library is addressed through its name, drop its 'inc_dirs'"
          );

        if(!string.IsNullOrEmpty(included.name))
        {
          if(proj.prefix2proj.TryGetValue(included.name, out var claimed_by) && claimed_by != canon)
            throw new Exception(
              $"Library name '{included.name}' is declared by two projects: " +
              $"'{claimed_by}' and '{included_file}'"
            );
          proj.prefix2proj[included.name] = canon;
        }

        foreach(var src_dir in included.src_dirs)
        {
          var entry = NormalizePath(included_file, src_dir);
          proj.src_dirs.Add(entry);
          if(!string.IsNullOrEmpty(included.name))
            proj.dir2prefix[entry] = included.name;
        }

        foreach(var inc_dir in included.inc_dirs)
        {
          var entry = NormalizePath(included_file, inc_dir);
          proj.inc_dirs.Add(entry);
          if(!string.IsNullOrEmpty(included.name))
            proj.dir2prefix[entry] = included.name;
        }

      }

      visiting.Remove(canon);
    }
  }

  static string DefaultProjectTempDir(string proj_file)
  {
    string key = string.IsNullOrEmpty(proj_file) ? Guid.NewGuid().ToString() : Path.GetFullPath(proj_file);
    return BuildUtils.NormalizeFilePath(Path.Combine(Path.GetTempPath(), "bhl_" + ShortHash(key)));
  }

  static bool HasCsSources(BindingsEntryConf b)
  {
    return b.sources.Any(s => s.EndsWith(".cs"));
  }

  string AutoBindingsDllPath(BindingsEntryConf b)
  {
    string ext = ".bhc";
    return BuildUtils.NormalizeFilePath(Path.Combine(tmp_dir, "bindings" + ext));
  }

  static string ShortHash(string s)
  {
    using(var md5 = System.Security.Cryptography.MD5.Create())
    {
      var bytes = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s));
      var sb = new System.Text.StringBuilder();
      foreach(var b in bytes)
        sb.Append(b.ToString("x2"));
      return sb.ToString().Substring(0, 12);
    }
  }

  bool TryGetScriptedBindings(
      BindingsEntryConf b,
      out List<string> bindings_scripts,
      out string func_name,
      out string bindings_bytecode_file
      )
  {
    //TODO: make it configurable as well?
    func_name = DefaultBindingsScriptName;

    var tmp_scripts = b.sources.Where(f => f.EndsWith(".bhl")).ToList();
    bindings_scripts = new List<string>();
    foreach(var s in tmp_scripts)
      bindings_scripts.AddRange(BuildUtils.Glob(s));

    bindings_bytecode_file = null;
    if(!string.IsNullOrEmpty(b.dll) && b.dll.EndsWith(".bhc"))
      bindings_bytecode_file = b.dll;

    return bindings_scripts.Count > 0 || !string.IsNullOrEmpty(bindings_bytecode_file);
  }

  IUserBindings LoadBindingsEntry(BindingsEntryConf b)
  {
    if(!string.IsNullOrEmpty(b.dll) && b.dll.EndsWith(".dll"))
      return new DllBindings(b.dll);

#if (BHL_PARSER || UNITY_EDITOR)
    if(HasCsSources(b))
    {
      var cs_files = new List<string>();
      foreach(var s in b.sources.Where(f => f.EndsWith(".cs")))
        cs_files.AddRange(BuildUtils.Glob(s));
      return new CsSourceBindings(cs_files);
    }
#endif

    if(TryGetScriptedBindings(b, out var bindings_scripts, out string func_name, out var bindings_bytecode_file))
      return new ScriptedBindings(bindings_scripts, func_name, use_cache, bindings_bytecode_file, tmp_dir);

    return new EmptyUserBindings();
  }

  //NOTE: build/LSP-time loading, via dll loading and/or the compiler frontend
  public IUserBindings LoadBindings()
  {
    return bindings.Count == 0 ? new EmptyUserBindings() : LoadBindingsEntry(bindings[0]);
  }
}
}
