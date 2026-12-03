using System;
using System.IO;
using System.Collections.Generic;
using Mono.Options;
using ThreadTask = System.Threading.Tasks.Task;
using bhl.spike.clr;

namespace bhl.taskman
{

//CLR spike: runs a project's front end and writes C# for the modules asked for, rather than
//bytecode. The point is to find what the emitter refuses on real scripts
public static partial class Tasks
{
  class EmitCsArgs
  {
    public ProjectConf proj = new ProjectConf();
    public List<string> match = new List<string>();
    public string outfile = "";
    public string cls = "BhlScript";
    public string manifest = "";
    public CsEmitter.Style style = CsEmitter.Style.Frames;
    public List<string> stack = new List<string>();
  }

  //collects the ASTs of the modules whose file matches, and leaves the rest alone
  class CollectingPostProc : IFrontPostProcessor
  {
    public List<string> match;
    public List<(AST_Module ast, Namespace ns)> taken = new List<(AST_Module, Namespace)>();
    public List<string> taken_files = new List<string>();

    public ANTLR_Processor.Result Patch(ANTLR_Processor.Result result, string src_file)
    {
      foreach(var m in match)
      {
        if(src_file.Contains(m))
        {
          taken.Add((result.ast, result.module.ns));
          taken_files.Add(src_file);
          break;
        }
      }
      return result;
    }

    public void Tally() {}
  }

  [Task(desc: "CLR spike: emits C# for a bhl.proj's modules (--match=<part of a path>)")]
  public static async ThreadTask emit_cs(Taskman tm, string[] args)
  {
    var a = new EmitCsArgs();
    var opts = new OptionSet() {
      { "proj=", "bhl.proj file", v => a.proj = ProjectConf.ReadFromFile(v) },
      { "match=", "emit modules whose path contains this (repeatable)", v => a.match.Add(v) },
      { "out=", "write here instead of stdout", v => a.outfile = v },
      { "class=", "name of the generated class", v => a.cls = v },
      { "manifest=", "native_manifest.json: what each native symbol is in C#", v => a.manifest = v },
      { "style=", "frames (default) or async - CoroLite's own shape", v =>
        a.style = v == "async" ? CsEmitter.Style.Async : CsEmitter.Style.Frames },
      //NOTE: regenerating the manifest means a Unity round trip, so which natives cannot be
      //      called direct is said here too - a name a compile error named goes in and the
      //      next emit routes it through the stack
      { "stack=", "call this native through the stack (repeatable, or a file of names)",
        v => { if(File.Exists(v)) a.stack.AddRange(File.ReadAllLines(v)); else a.stack.Add(v); } },
    };
    var extra = opts.Parse(args);

    if(a.match.Count == 0)
      throw new Exception("nothing to emit: pass --match=<part of a module's path>");

    //NOTE: a cache hit skips parsing, and parsing is where the ASTs come from
    a.proj.use_cache = false;

    var logger = new Logger(a.proj.verbosity, new ConsoleLogger());

    var collector = new CollectingPostProc() { match = a.match };

    var files = new List<string>();
    a.proj.CollectSourceFiles(files);

    var conf = new CompileConf();
    conf.proj = a.proj;
    conf.logger = logger;
    conf.args_signature = Guid.NewGuid().ToString(); //NOTE: never a cache hit - we need the ASTs
    conf.self_file = BuildUtils.GetSelfFile();
    conf.files = BuildUtils.NormalizeFilePaths(files);
    conf.bindings = a.proj.LoadBindings();
    conf.postproc = collector;


    var result = await new CompilationExecutor().Exec(conf);

    if(result.errors.Count > 0)
    {
      foreach(var err in result.errors)
        ErrorUtils.OutputError(err.file, err.range.start.line, err.range.start.column, err.text);
      throw new Exception("the project does not compile");
    }

    if(collector.taken.Count == 0)
      throw new Exception("no module matched " + string.Join(", ", a.match));

    foreach(var f in collector.taken_files)
      Console.Error.WriteLine("emitting: " + f);

    NativeManifest manifest = null;
    if(!string.IsNullOrEmpty(a.manifest))
    {
      manifest = NativeManifest.FromJson(File.ReadAllText(a.manifest));

      var stacked = new HashSet<string>();
      foreach(var n in a.stack)
      {
        string t = n.Trim();
        if(t.Length > 0 && !t.StartsWith("#"))
          stacked.Add(t);
      }
      int dropped = manifest.entries.RemoveAll(e => stacked.Contains(e.bhl));

      Console.Error.WriteLine($"manifest: {manifest.entries.Count} entries" +
        (dropped > 0 ? $" ({dropped} sent to the stack)" : ""));
    }

    string cs = CsEmitter.Emit(collector.taken, a.cls, manifest, style: a.style);

    if(string.IsNullOrEmpty(a.outfile))
      Console.WriteLine(cs);
    else
    {
      File.WriteAllText(a.outfile, cs);
      Console.Error.WriteLine($"{a.outfile}: {cs.Split('\n').Length} lines");
    }
  }
}

}
