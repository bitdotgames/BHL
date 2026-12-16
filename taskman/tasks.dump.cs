using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using Mono.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using bhl.marshall;
using ThreadTask = System.Threading.Tasks.Task;

#pragma warning disable CS8981

namespace bhl.taskman;

public static partial class Tasks
{
  static void dump_usage(string msg = "")
  {
    Console.WriteLine("Usage:");
    Console.WriteLine("bhl dump <path_to_bundle> [--symbols]");
    Console.WriteLine(msg);
    Environment.Exit(1);
  }

  public class DumpArgs
  {
    public bool include_symbols = false;
  }

  //NOTE: shared by dump() for real parsing and by 'bhl help dump' for documentation
  //      (see the '_options' convention in tasks.cs's help task)
  static OptionSet dump_options(DumpArgs a) => new OptionSet()
  {
    {
      "symbols", "also dump declared namespaces/functions/classes/interfaces/enums with their types",
      v => a.include_symbols = v != null
    }
  };

  [Task(verbose: false, desc: "Dumps a compiled .bhc bundle's meta info as JSON")]
  public static ThreadTask dump(Taskman tm, string[] args)
  {
    var a = new DumpArgs();
    var p = dump_options(a);

    List<string> extra;
    try
    {
      extra = p.Parse(args);
    }
    catch(OptionException e)
    {
      dump_usage(e.Message);
      return ThreadTask.CompletedTask;
    }

    if(extra.Count == 0 || string.IsNullOrEmpty(extra[0]))
      dump_usage("No bundle file specified");

    string path = extra[0];
    if(!File.Exists(path))
      dump_usage("File not found: " + path);

    JObject root;
    try
    {
      root = DumpBundle(path, a.include_symbols);
    }
    catch(Exception e)
    {
      dump_usage("Not a valid bhl bundle: " + e.Message);
      return ThreadTask.CompletedTask;
    }

    Console.WriteLine(root.ToString(Formatting.Indented));

    return ThreadTask.CompletedTask;
  }

  static JObject DumpBundle(string path, bool include_symbols)
  {
    var root = new JObject();
    root["path"] = Path.GetFullPath(path);
    root["file_size"] = new FileInfo(path).Length;

    var modules = new JArray();
    var name2mod = new Dictionary<string, JObject>();
    var module_names = new List<string>();

    using(var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
    {
      var loader = new ModuleLoader(new Types(), fs);

      root["format"] = ModuleDeclared.FORMAT_VERSION;
      root["modules_count"] = loader.Entries.Count;
      root["blobs_count"] = loader.Blobs.Count;

      foreach(var kv in loader.Entries)
      {
        var blob = loader.Blobs[kv.Value.blob];

        var mod = new JObject();
        mod["name"] = kv.Key;
        mod["codec"] = blob.codec == ModuleLoader.CODEC_RAW ? "raw" : blob.codec == ModuleLoader.CODEC_LZ4 ? "lz4" : blob.codec.ToString();
        mod["blob"] = kv.Value.blob;
        mod["size"] = kv.Value.len;
        if(loader.AttrsIndexed)
          mod["attrs"] = new JArray(kv.Value.attrs ?? new List<string>());

        modules.Add(mod);
        name2mod[kv.Key] = mod;
        module_names.Add(kv.Key);
      }
    }

    root["modules"] = modules;

    //NOTE: walking the actual symbol table requires resolving imports/types,
    //      which ModuleDeclared.Setup() does on its own - no VM/bytecode
    //      execution needed (no init code, no global var initializers, no
    //      native bindings called), we just supply it a callback that loads
    //      and sets up sibling modules from this same bundle on demand
    if(include_symbols)
    {
      var types = new Types();
      using(var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
      {
        var loader = new ModuleLoader(types, fs);
        var decl_cache = new Dictionary<string, ModuleDeclared>();

        ModuleDeclared LoadDecl(string dep_name)
        {
          if(decl_cache.TryGetValue(dep_name, out var cached))
            return cached;

          //NOTE: native pseudo-modules (std, :std:io, :std:symbols, ...) are
          //      registered directly on Types rather than stored in the
          //      bundle; they're hand-built in C#, already fully resolved,
          //      and (like in the real VM) never go through
          //      ModuleDeclared.Setup() - used as-is
          var native = types.FindRegisteredModule(dep_name);
          if(native != null)
          {
            decl_cache[dep_name] = native;
            return native;
          }

          var decl = loader.Load(dep_name, null);
          if(decl == null)
            throw new Exception("module not found: " + dep_name);

          //NOTE: cache before Setup() so mutually recursive imports resolve
          //      to this same (still-being-set-up) instance instead of
          //      recursing forever; if Setup() fails partway we evict it so
          //      a later module doesn't silently reuse a half-set-up instance
          decl_cache[dep_name] = decl;
          try
          {
            decl.Setup(LoadDecl);
          }
          catch
          {
            decl_cache.Remove(dep_name);
            throw;
          }

          return decl;
        }

        foreach(var name in module_names)
        {
          var mod = name2mod[name];
          try
          {
            var decl = LoadDecl(name);
            mod["symbols"] = DumpNamespaceMembers(decl.ns);
          }
          catch(Exception e)
          {
            mod["symbols_error"] = e.Message;
          }
        }
      }
    }

    return root;
  }

  //NOTE: dumps only the symbols actually declared in 'ns' itself, skipping
  //      shadow namespaces created by Namespace.Link() for imported/builtin symbols
  static JArray DumpNamespaceMembers(Namespace ns)
  {
    var arr = new JArray();
    for(int i = 0; i < ns.members.Count; ++i)
    {
      var m = ns.members[i];
      if(m is Namespace child)
      {
        if(!child.IsLinkedShadow)
          arr.Add(DumpSymbol(child));
      }
      else
        arr.Add(DumpSymbol(m));
    }
    return arr;
  }

  static JObject DumpSymbol(Symbol sym)
  {
    switch(sym)
    {
      case Namespace ns:
        return new JObject
        {
          ["kind"] = "namespace",
          ["name"] = ns.name,
          ["members"] = DumpNamespaceMembers(ns)
        };

      case EnumSymbol en:
      {
        var values = new JArray();
        foreach(var item in en)
          if(item is EnumItemSymbol eis)
            values.Add(new JObject { ["name"] = eis.name, ["value"] = eis.val });

        return new JObject
        {
          ["kind"] = "enum",
          ["name"] = en.name,
          ["native"] = en is EnumSymbolNative,
          ["values"] = values
        };
      }

      case InterfaceSymbol ifs:
      {
        var inherits = new JArray();
        for(int i = 0; i < ifs.inherits.Count; ++i)
          inherits.Add(((Symbol)ifs.inherits[i]).GetFullTypePath().ToString());

        var methods = new JArray();
        foreach(var m in ifs)
          if(m is FuncSymbol fs)
            methods.Add(DumpSymbol(fs));

        return new JObject
        {
          ["kind"] = "interface",
          ["name"] = ifs.name,
          ["native"] = ifs is InterfaceSymbolNative,
          ["inherits"] = inherits,
          ["methods"] = methods
        };
      }

      case ClassSymbol cs:
      {
        var implements = new JArray();
        for(int i = 0; i < cs.implements.Count; ++i)
          implements.Add(((Symbol)cs.implements[i]).GetFullTypePath().ToString());

        //NOTE: iterating 'cs' gives the flattened member list including inherited
        //      ones (valid only once the class went through Setup()); filtering by
        //      scope keeps only the members actually declared in this class
        var members = new JArray();
        foreach(var m in cs)
          if(m.scope == cs)
            members.Add(DumpSymbol(m));

        return new JObject
        {
          ["kind"] = "class",
          ["name"] = cs.name,
          ["native"] = cs is ClassSymbolNative,
          ["super_class"] = ((Symbol)cs.super_class)?.GetFullTypePath().ToString(),
          ["implements"] = implements,
          ["members"] = members
        };
      }

      case FuncSymbol fn:
      {
        var fargs = new JArray();
        foreach(var a in fn)
          if(a is FuncArgSymbol arg && arg.name != "this")
            fargs.Add(new JObject
            {
              ["name"] = arg.name,
              ["type"] = arg.type.ToString(),
              ["is_ref"] = arg.is_ref
            });

        return new JObject
        {
          ["kind"] = "func",
          ["name"] = fn.name,
          ["native"] = fn is FuncSymbolNative,
          ["coro"] = fn.attribs.HasFlag(FuncAttrib.Coro),
          ["static"] = fn.attribs.HasFlag(FuncAttrib.Static),
          ["virtual"] = fn.attribs.HasFlag(FuncAttrib.Virtual),
          ["override"] = fn.attribs.HasFlag(FuncAttrib.Override),
          ["return_type"] = fn.signature.return_type.ToString(),
          ["args"] = fargs
        };
      }

      case VariableSymbol vs:
        return new JObject
        {
          ["kind"] = vs is GlobalVariableSymbol ? "gvar" : vs is FieldSymbol ? "field" : "var",
          ["name"] = vs.name,
          ["type"] = vs.type.ToString()
        };

      default:
        return new JObject
        {
          ["kind"] = sym.GetType().Name,
          ["name"] = sym.name
        };
    }
  }
}
