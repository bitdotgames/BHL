using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class BHL_TestBase
{
  public const string TestModuleName = "";

  protected static void BindMin(Types ts)
  {
    var fn = new FuncSymbolNative(new Origin(), "min", ts.T("float"),
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        float b = exec.stack.Pop();
        float a = exec.stack.Pop();
        exec.stack.Push(a > b ? b : a);
        return null;
      },
      new FuncArgSymbol("a", ts.T("float")),
      new FuncArgSymbol("b", ts.T("float"))
    );
    ts.ns.Define(fn);
  }

  public struct IntStruct
  {
    public int n;

    public static void Decode(Val v, ref IntStruct dst)
    {
      dst.n = (int)v.num;
    }

    public static void Encode(ref Val v, IntStruct src, IType type)
    {
      v.type = type;
      v.num = src.n;
    }

    public void Add(int a)
    {
      n += a;
    }
  }

  public static void BindIntStructEncoded(Types ts)
  {
    {
      var cl = new ClassSymbolNative(new Origin(), "IntStruct",
        delegate(VM.ExecState exec, ref Val v, IType type)
        {
          var s = new IntStruct();
          IntStruct.Encode(ref v, s, type);
        }
      );

      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "n", Types.Int,
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var s = new IntStruct();
          IntStruct.Decode(ctx, ref s);
          v.num = s.n;
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var s = new IntStruct();
          IntStruct.Decode(ctx, ref s);
          s.n = (int)v.num;
          IntStruct.Encode(ref ctx, s, ctx.type);
        }
      ));

      {
        var m = new FuncSymbolNative(new Origin(), "Add", ts.T("void"),
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            ref var self = ref exec.GetSelfRef();
            var s = new IntStruct();
            IntStruct.Decode(self, ref s);

            int a = exec.stack.Pop();
            exec.stack.Pop(); //self is also passed on the stack

            s.Add(a);
            IntStruct.Encode(ref self, s, self.type);

            return null;
          },
          new FuncArgSymbol("a", ts.T("int"))
        );

        cl.Define(m);
      }

      cl.Setup();
    }
  }

  public static void BindIntStructAsObjUnsafe(Types ts)
  {
    {
      var cl = new ClassSymbolNative(new Origin(), "IntStruct",
        delegate(VM.ExecState exec, ref Val v, IType type)
        {
          var s = new IntStruct();
          v.type = type;
          v.obj = s;
        }
      );

      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "n", Types.Int,
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          ref var s = ref Unsafe.Unbox<IntStruct>(ctx.obj);
          v.num = s.n;
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var s = (IntStruct)ctx.obj;
          s.n = (int)v.num;
          ctx.obj = s; //copy on write
        }
      ));

      {
        var m = new FuncSymbolNative(new Origin(), "Add", ts.T("void"),
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            ref var self = ref exec.GetSelfRef();
            var s = (IntStruct)self.obj;

            int a = exec.stack.Pop();
            exec.stack.Pop(); //self is also passed on the stack

            s.Add(a);
            self.obj = s; //copy on write

            return null;
          },
          new FuncArgSymbol("a", ts.T("int"))
        );

        cl.Define(m);
      }

      cl.Setup();
    }
  }

  public static void BindIntStructAsObj(Types ts)
  {
    {
      var cl = new ClassSymbolNative(new Origin(), "IntStruct",
        delegate(VM.ExecState exec, ref Val v, IType type)
        {
          var s = new IntStruct();
          v.type = type;
          v.obj = s;
        }
      );

      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "n", Types.Int,
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var s = (IntStruct)ctx.obj;
          v.num = s.n;
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var s = (IntStruct)ctx.obj;
          s.n = (int)v.num;
          //NOTE: this is basically copy-on-write
          ctx.obj = s;
        }
      ));

      {
        var m = new FuncSymbolNative(new Origin(), "Add", ts.T("void"),
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            ref var self = ref exec.GetSelfRef();
            var s = (IntStruct)self.obj;

            int a = exec.stack.Pop();
            exec.stack.Pop(); //self is also passed on the stack

            s.Add(a);
            //NOTE: this is basically copy-on-write
            self.obj = s;

            return null;
          },
          new FuncArgSymbol("a", ts.T("int"))
        );

        cl.Define(m);
      }

      cl.Setup();
    }
  }

  public class StringClass
  {
    public string str;
  }

  public void BindStringClass(Types ts)
  {
    {
      var cl = new ClassSymbolNative(new Origin(), "StringClass",
        delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new StringClass(), type); }
      );

      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "str", ts.T("string"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var c = (StringClass)ctx.obj;
          v.SetStr(c.str);
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var c = (StringClass)ctx.obj;
          c.str = v.str;
          ctx.SetObj(c, ctx.type);
        }
      ));
      cl.Setup();
    }
  }

  public void BindFail(Types ts)
  {
    var fn = new FuncSymbolNative(new Origin(), "fail", ts.T("void"),
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        exec.status = BHS.FAILURE;
        return null;
      }
    );
    ts.ns.Define(fn);
  }

  public class Color
  {
    public float r;
    public float g;

    public override string ToString()
    {
      return "[r=" + r + ",g=" + g + "]";
    }
  }

  public class ColorAlpha : Color
  {
    public float a;

    public override string ToString()
    {
      return "[r=" + r + ",g=" + g + ",a=" + a + "]";
    }
  }

  public class ColorNested
  {
    public Color c = new Color();
  }

  public ClassSymbolNative BindColor(Types ts, bool call_setup = true)
  {
    var cl = new ClassSymbolNative(new Origin(), "Color", typeof(Color),
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Color(), type); }
    );

    ts.ns.Define(cl);
    cl.Define(new FieldSymbol(new Origin(), "r", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
      {
        var c = (Color)ctx.obj;
        v.SetFlt(c.r);
      },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
      {
        var c = (Color)ctx.obj;
        c.r = (float)v.num;
        ctx.SetObj(c, ctx.type);
      }
    ));
    cl.Define(new FieldSymbol(new Origin(), "g", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
      {
        var c = (Color)ctx.obj;
        v.SetFlt(c.g);
      },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
      {
        var c = (Color)ctx.obj;
        c.g = (float)v.num;
        ctx.SetObj(c, ctx.type);
      }
    ));

    {
      var m = new FuncSymbolNative(new Origin(), "Add", ts.T("Color"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          float k = exec.stack.Pop();
          var c = (Color)exec.stack.Pop().obj;

          var newc = new Color();
          newc.r = c.r + k;
          newc.g = c.g + k;

          var v = Val.NewObj(newc, ts.T("Color").Get());
          exec.stack.Push(v);

          return null;
        },
        new FuncArgSymbol("k", ts.T("float"))
      );

      cl.Define(m);
    }

    {
      var m = new FuncSymbolNative(new Origin(), "mult_summ", ts.T("float"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          double k = exec.stack.Pop();
          var c = (Color)exec.stack.Pop().obj;
          exec.stack.Push((c.r * k) + (c.g * k));
          return null;
        },
        new FuncArgSymbol("k", ts.T("float"))
      );

      cl.Define(m);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "mkcolor", ts.T("Color"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          double r = exec.stack.Pop();
          var c = new Color();
          c.r = (float)r;
          var v = Val.NewObj(c, ts.T("Color").Get());
          exec.stack.Push(v);
          return null;
        },
        new FuncArgSymbol("r", ts.T("float"))
      );

      ts.ns.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "mkcolor_null", ts.T("Color"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          exec.stack.Push(VM.Null);
          return null;
        }
      );

      ts.ns.Define(fn);
    }

    var arrT_Color = new NativeListTypeSymbol<Color>(
      new Origin(),
      "ArrayT_Color",
      (v) => (Color)v.obj,
      (itype, n) => Val.NewObj(n, cl),
      ts.T("Color")
    );
    ts.ns.Define(arrT_Color);
    arrT_Color.Setup();

    if(call_setup)
      cl.Setup();
    return cl;
  }

  public void BindColorAlpha(Types ts)
  {
    BindColor(ts);

    {
      var cl = new ClassSymbolNative(new Origin(), "ColorAlpha", ts.T("Color"),
        (VM.ExecState exec, ref Val v, IType type) => v.SetObj(new ColorAlpha(), type),
        typeof(ColorAlpha)
      );

      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "a", ts.T("float"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var c = (ColorAlpha)ctx.obj;
          v.num = c.a;
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var c = (ColorAlpha)ctx.obj;
          c.a = (float)v.num;
          ctx.SetObj(c, ctx.type);
        }
      ));

      {
        var m = new FuncSymbolNative(new Origin(), "mult_summ_alpha", ts.T("float"),
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            var c = (ColorAlpha)exec.stack.Pop().obj;

            exec.stack.Push((c.r * c.a) + (c.g * c.a));

            return null;
          }
        );

        cl.Define(m);
        cl.Setup();
      }
    }
  }

  public struct MasterStruct
  {
    public StringClass child;
    public StringClass child2;
    public IntStruct child_struct;
    public IntStruct child_struct2;
  }

  public void BindMasterStruct(Types ts)
  {
    BindStringClass(ts);
    BindIntStructEncoded(ts);

    {
      var cl = new ClassSymbolNative(new Origin(), "MasterStruct",
        delegate(VM.ExecState exec, ref Val v, IType type)
        {
          var o = new MasterStruct();
          o.child = new StringClass();
          o.child2 = new StringClass();
          v.SetObj(o, type);
        }
      );

      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "child", ts.T("StringClass"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          v.SetObj(c.child, fld.type.Get());
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          c.child = (StringClass)v.obj;
          ctx.SetObj(c, ctx.type);
        }
      ));

      cl.Define(new FieldSymbol(new Origin(), "child2", ts.T("StringClass"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          v.SetObj(c.child2, fld.type.Get());
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          c.child2 = (StringClass)v.obj;
          ctx.SetObj(c, ctx.type);
        }
      ));

      cl.Define(new FieldSymbol(new Origin(), "child_struct", ts.T("IntStruct"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          IntStruct.Encode(ref v, c.child_struct, fld.type.Get());
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          IntStruct s = new IntStruct();
          IntStruct.Decode(v, ref s);
          c.child_struct = s;
          ctx.SetObj(c, ctx.type);
        }
      ));

      cl.Define(new FieldSymbol(new Origin(), "child_struct2", ts.T("IntStruct"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          IntStruct.Encode(ref v, c.child_struct2, fld.type.Get());
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var c = (MasterStruct)ctx.obj;
          IntStruct s = new IntStruct();
          IntStruct.Decode(v, ref s);
          c.child_struct2 = s;
          ctx.SetObj(c, ctx.type);
        }
      ));
      cl.Setup();
    }
  }

  public class Foo
  {
    public int hey;
    public List<Color> colors = new List<Color>();
    public Color sub_color = new Color();

    public void reset()
    {
      hey = 0;
      colors.Clear();
      sub_color = new Color();
    }
  }

  public void BindFoo(Types ts)
  {
    {
      var cl = new ClassSymbolNative(new Origin(), "Foo",
        delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Foo(), type); }
      );
      ts.ns.Define(cl);

      cl.Define(new FieldSymbol(new Origin(), "hey", Types.Int,
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var f = (Foo)ctx.obj;
          v.SetNum(f.hey);
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var f = (Foo)ctx.obj;
          f.hey = (int)v.num;
          ctx.SetObj(f, ctx.type);
        }
      ));
      cl.Define(new FieldSymbol(new Origin(), "colors", ts.T("ArrayT_Color"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var f = (Foo)ctx.obj;
          v.SetObj(f.colors, fld.type.Get());
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var f = (Foo)ctx.obj;
          f.colors = (List<Color>)v.obj;
        }
      ));
      cl.Define(new FieldSymbol(new Origin(), "sub_color", ts.T("Color"),
        delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
        {
          var f = (Foo)ctx.obj;
          v.SetObj(f.sub_color, fld.type.Get());
        },
        delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
        {
          var f = (Foo)ctx.obj;
          f.sub_color = (Color)v.obj;
          ctx.SetObj(f, ctx.type);
        }
      ));
      cl.Setup();
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "PassthruFoo", ts.T("Foo"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          exec.stack.Push(exec.stack.Pop());
          return null;
        },
        new FuncArgSymbol("foo", ts.T("Foo"))
      );

      ts.ns.Define(fn);
    }
  }

  public class Bar
  {
    public int Int;
    public float Flt;
    public string Str;
  }

  public ClassSymbolNative BindBar(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Bar",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Bar(), type); }
    );

    ts.ns.Define(cl);
    cl.Define(new FieldSymbol(new Origin(), "Int", Types.Int,
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
      {
        var c = (Bar)ctx.obj;
        v.SetNum(c.Int);
      },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
      {
        var c = (Bar)ctx.obj;
        c.Int = (int)v.num;
        ctx.SetObj(c, ctx.type);
      }
    ));
    cl.Define(new FieldSymbol(new Origin(), "Flt", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
      {
        var c = (Bar)ctx.obj;
        v.SetFlt(c.Flt);
      },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
      {
        var c = (Bar)ctx.obj;
        c.Flt = (float)v.num;
        ctx.SetObj(c, ctx.type);
      }
    ));
    cl.Define(new FieldSymbol(new Origin(), "Str", ts.T("string"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
      {
        var c = (Bar)ctx.obj;
        v.SetStr(c.Str);
      },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
      {
        var c = (Bar)ctx.obj;
        c.Str = (string)v.obj;
        ctx.SetObj(c, ctx.type);
      }
    ));

    cl.Setup();
    return cl;
  }

  public FuncSymbolNative BindTrace(Types ts, StringBuilder log)
  {
    var fn = new FuncSymbolNative(new Origin(), "trace", Types.Void,
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        string str = exec.stack.Pop();
        //for extra debug
        //Console.WriteLine(str);
        log.Append(str);
        return null;
      },
      new FuncArgSymbol("str", ts.T("string"))
    );
    ts.ns.Define(fn);
    return fn;
  }

  //simple console outputting version
  public void BindLog(Types ts)
  {
    {
      var fn = new FuncSymbolNative(new Origin(), "log", Types.Void,
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          string str = exec.stack.Pop().str;
          Console.WriteLine(str);
          return null;
        },
        new FuncArgSymbol("str", ts.T("string"))
      );
      ts.ns.Define(fn);
    }
  }

  public VM MakeVM(
    string bhl,
    Action<Types> ts_fn = null,
    bool show_ast = false,
    bool show_bytes = false,
    bool show_parse_tree = false,
    HashSet<string> defines = null
  )
  {
    //NOTE: every test that builds a VM from source carries a program with a known meaning -
    //      with BHL_CLR_DIFF set it goes through the emitter as well, see ClrDiff
    if(ClrDiff.on)
    {
      ClrDiff.Emitted(bhl, ts_fn, defines);
      ClrDiff.expect = true;
    }

    return MakeVM(
      Compile(
        bhl,
        ts_fn,
        show_ast: show_ast,
        show_bytes: show_bytes,
        show_parse_tree: show_parse_tree,
        defines: defines
      ),
      ts_fn);
  }

  public static VM MakeVM(bhl.ModuleDeclared orig_cm, Action<Types> ts_fn = null)
  {
    if(ClrDiff.on && !ClrDiff.expect)
      ClrDiff.Clear();
    ClrDiff.expect = false;

    Types ts = new Types();
    ts_fn?.Invoke(ts);

    //let's serialize/unserialize the compiled module so that
    //it's going to go through the full compilation cycle
    var ms = new MemoryStream();
    orig_cm.ToStream(ms);

    var decl = ModuleDeclared.FromStream(ts, new MemoryStream(ms.GetBuffer()));

    var vm = new VM(ts);
    vm.LoadModule(new bhl.Module(decl));
    return vm;
  }

  public static List<string> MakeFiles(Dictionary<string, string> file2src, bool clean_dir = true)
  {
    if(clean_dir)
      CleanTestDir();

    var files = new List<string>();
    foreach(var kv in file2src)
      NewTestFile(kv.Key, kv.Value, ref files);
    return files;
  }

  public static async Task<VM> MakeVM(CompileConf conf, Action<Types> ts_fn = null, CompilationExecutor exec = null)
  {
    Types ts = new Types();
    ts_fn?.Invoke(ts);

    var stream = await CompileFiles(exec ?? new CompilationExecutor(), conf);

    var loader = new ModuleLoader(ts, stream);
    var vm = new VM(ts, loader);
    return vm;
  }

  public static async Task<VM> MakeVM(List<string> files, Action<Types> ts_fn = null,
    bool use_cache = false, bool show_bytes = false, CompilationExecutor executor = null)
  {
    Types ts = new Types();
    ts_fn?.Invoke(ts);

    var loader = new ModuleLoader(ts,
      await CompileFiles(files, ts_fn, use_cache: use_cache, show_bytes: show_bytes, executor: executor)
      );
    var vm = new VM(ts, loader);
    return vm;
  }

  public static Task<VM> MakeVM(Dictionary<string, string> file2src, Action<Types> ts_fn = null, bool clean_dir = true,
    bool use_cache = false, bool show_bytes = false)
  {
    return MakeVM(MakeFiles(file2src, clean_dir), ts_fn, use_cache: use_cache, show_bytes: show_bytes);
  }

  public VM.Fiber Execute(VM vm, string fn_name, params Val[] args)
  {
    return Execute(vm, fn_name, new FuncArgsInfo(args?.Length ?? 0), args);
  }

  public VM.Fiber Execute(VM vm, string fn_name, FuncArgsInfo args_info, params Val[] args)
  {
    var fb = vm.Start(fn_name, args_info, new StackList<Val>(args));
    const int LIMIT = 20;
    int c = 0;
    for(; c < LIMIT; ++c)
    {
      if(!vm.Tick())
      {
        if(ClrDiff.on)
          ClrDiff.Ran(fn_name, args, fb);
        return fb;
      }
    }
    throw new Exception("Too many iterations: " + c);
  }

  public class TestImporter : IModuleLoader
  {
    public Dictionary<string, bhl.ModuleDeclared> mods = new Dictionary<string, bhl.ModuleDeclared>();

    public bhl.ModuleDeclared Load(string name, INamedResolver resolver)
    {
      return mods[name];
    }
  }

  public static void CleanTestDir()
  {
    string dir = TestDirPath();
    if(Directory.Exists(dir))
      Directory.Delete(dir, true /*recursive*/);
  }

  public static int NewTestFile(string path, string text, ref List<string> files, bool unique = false)
  {
    string full_path = Path.Combine(TestDirPath(), path);
    if(unique)
      files.Remove(full_path);
    Directory.CreateDirectory(Path.GetDirectoryName(full_path));
    File.WriteAllText(full_path, text);
    files.Add(full_path);
    return files.Count - 1;
  }

  public static int ConstIdx(bhl.ModuleDeclared module, string str)
  {
    for(int i = 0; i < module.compiled.constants.Length; ++i)
    {
      var cn = module.compiled.constants[i];
      if(cn.type == ConstType.STR && cn.str == str)
        return i;
    }

    throw new Exception("Constant not found: " + str);
  }

  public static int ConstIdx(bhl.ModuleDeclared module, int num)
  {
    for(int i = 0; i < module.compiled.constants.Length; ++i)
    {
      var cn = module.compiled.constants[i];
      if(cn.type == ConstType.INT && cn.num == num)
        return i;
    }

    throw new Exception("Constant not found: " + num);
  }

  public static int ConstIdx(bhl.ModuleDeclared module, double num)
  {
    for(int i = 0; i < module.compiled.constants.Length; ++i)
    {
      var cn = module.compiled.constants[i];
      if(cn.type == ConstType.FLT && cn.num == num)
        return i;
    }

    throw new Exception("Constant not found: " + num);
  }

  public static int ConstIdx(bhl.ModuleDeclared module, bool v)
  {
    for(int i = 0; i < module.compiled.constants.Length; ++i)
    {
      var cn = module.compiled.constants[i];
      if(cn.type == ConstType.BOOL && cn.num == (v ? 1 : 0))
        return i;
    }

    throw new Exception("Constant not found: " + v);
  }

  public static int TypeIdx(bhl.ModuleDeclared module, ProxyType v)
  {
    return module.compiled.type_refs.GetIndex(v);
  }

  public static int ConstNullIdx(bhl.ModuleDeclared module)
  {
    for(int i = 0; i < module.compiled.constants.Length; ++i)
    {
      var cn = module.compiled.constants[i];
      if(cn.type == ConstType.NIL)
        return i;
    }

    throw new Exception("Constant null not found");
  }

  public void CommonChecks(VM vm, bool check_frames = true,
    bool check_fibers = true, bool check_coros = true, bool check_obj_nulls = true, bool unload_modules = true)
  {
    //forced cleanup of module globals
    if(unload_modules)
      vm.UnloadModules();

    if(vm.last_fiber != null)
      CommonChecks(vm.last_fiber, check_frames, check_obj_nulls);

    Assert.Equal(0, vm.vrefs_pool.BusyCount);
    Assert.Equal(0, vm.vlsts_pool.BusyCount);
    Assert.Equal(0, vm.fptrs_pool.BusyCount);
    if(check_fibers)
      Assert.Equal(0, vm.fibers_pool.BusyCount);
    //NOTE: thread wide rather than per VM, since a holder's pool is - with the suite running
    //      sequentially that still pins a leak to the test that caused it
    Assert.Equal(0, ValHolder.Outstanding);
    if(check_coros)
      Assert.Equal(vm.coro_pool.NewCount, vm.coro_pool.DelCount);
  }

  public static void CommonChecks(VM.Fiber fb, bool check_frames = true, bool check_obj_nulls = true)
  {
    if(check_frames)
      Assert.Equal(0, fb.exec.frames_count);
    Assert.Equal(0, fb.exec.stack.sp);
    //let's ensure that stack is properly cleaned up
    for(int i = 0; i < fb.exec.stack.vals.Length; ++i)
    {
      var val = fb.exec.stack.vals[i];
      //TODO: do we really need this check?
      if(check_obj_nulls && !(val.obj is string))
        Assert.Null(val.obj);
      Assert.Null(val._refc);
    }
  }

  public static string TestDirPath()
  {
    string self_bin = System.Reflection.Assembly.GetExecutingAssembly().Location;
    return Path.Combine(Path.GetDirectoryName(self_bin), "tmp", "tests");
  }

  public static bool IsUnix()
  {
    int p = (int)Environment.OSVersion.Platform;
    return (p == 4) || (p == 6) || (p == 128);
  }

  public static void AssertContains(string haystack, string needle)
  {
    if(haystack.IndexOf(needle) == -1)
      throw new Exception("String:\n" + haystack + "\n== doesn't contain ==\n" + needle);
  }

  public static void AssertEqual(string a, string b)
  {
    if(a != null && b != null && !a.Equals(b, StringComparison.Ordinal))
    {
      Console.WriteLine("A:\n" + a);
      Console.WriteLine("B:\n" + b);
    }

    Assert.Equal(a, b);
  }

  public void AssertError(Action action, string msg, PlaceAssert place_assert = null)
  {
    AssertError<Exception>(action, msg, place_assert);
  }

  public void AssertError<T>(Action action, string msg, PlaceAssert place_assert = null) where T : Exception
  {
    Exception err = null;
    try
    {
      action();
    }
    catch(T e)
    {
      err = e;
    }

    AssertError(err, msg, place_assert);
  }

  public async Task AssertErrorAsync<T>(Func<Task> action, string msg, PlaceAssert place_assert = null) where T : Exception
  {
    Exception err = null;
    try
    {
      await action();
    }
    catch(T e)
    {
      err = e;
    }

    AssertError(err, msg, place_assert);
  }

  public void AssertError(Exception err, string msg, PlaceAssert place_assert = null)
  {
    //let's normalize line endings
    msg = msg.Replace("\r", "");

    if(err == null)
      Assert.Fail("No error happened, expected: " + msg);

    //TODO: in case of multi errors we consider only the first one,
    //      probably it should be more flexible
    if(err is CompileErrorsException mex)
    {
      err = (Exception)mex.errors[0];
    }

    //let's normalize line endings
    var err_str = err.ToString().Replace("\r", "");
    var idx = err_str.IndexOf(msg);
    if(idx == -1)
    {
      Console.WriteLine("Actual:\n" + err_str);
      Console.WriteLine("Expected:\n" + msg);
    }

    Assert.Contains(msg, err_str);

    if(place_assert != null)
    {
      if(place_assert.err_type != null && err.GetType() != place_assert.err_type)
        Assert.Fail("Error types don't match, expected " + place_assert.err_type + ", got " + err.GetType());

      if(err is ICompileError cerr)
      {
        string place_err = ErrorUtils.ShowErrorPlace(place_assert.source, cerr.range);
        if(place_err.Trim('\r', '\n') != place_assert.expect.Trim('\r', '\n'))
          Console.WriteLine(err.StackTrace);
        Assert.Equal(place_err.Trim('\r', '\n'), place_assert.expect.Trim('\r', '\n'));
      }
      else
        Assert.Fail("No ICompileError occured, got " + err?.GetType().Name);
    }
  }

  public class PlaceAssert
  {
    public string source;
    public string expect;
    public System.Type err_type;

    public PlaceAssert(string source, string expect)
    {
      this.source = source;
      this.expect = expect;
    }

    public PlaceAssert(System.Type err_type, string source, string expect)
    {
      this.err_type = err_type;
      this.source = source;
      this.expect = expect;
    }
  }

  public static CompileConf MakeCompileConf(
    List<string> files,
    Action<Types> ts_fn = null,
    bool use_cache = false,
    int max_threads = 1,
    List<string> src_dirs = null,
    List<string> inc_paths = null
  )
  {
    Types ts = new Types();
    ts_fn?.Invoke(ts);

    var proj = new ProjectConf();
    proj.max_threads = max_threads;
    if(src_dirs != null)
    {
      foreach(var src_dir in src_dirs)
        proj.src_dirs.Add(src_dir);
    }
    else
      proj.src_dirs.Add(TestDirPath());

    if(inc_paths != null)
    {
      foreach(var path in inc_paths)
        proj.inc_path.Add(path);
    }

    proj.module_fmt = ModuleBinaryFormat.FMT_BIN;
    proj.result_file = TestDirPath() + "/result.bin";
    proj.tmp_dir = TestDirPath() + "/cache";
    proj.error_file = TestDirPath() + "/error.log";
    proj.use_cache = use_cache;
    proj.verbosity = 0;
    proj.Setup();

    var conf = new CompileConf();
    conf.ts = ts;
    conf.logger = new Logger(proj.verbosity, new ConsoleLogger());
    conf.proj = proj;
    conf.files = BuildUtils.NormalizeFilePaths(files);

    return conf;
  }

  //NOTE: returns stream of bhl compiled data
  public static async Task<Stream> CompileFiles(
    CompilationExecutor exec, CompileConf conf, bool show_bytes = false
    )
  {
    var result = await exec.Exec(conf);
    if(result.errors.Count > 0)
    {
      if(conf.proj.verbosity > 0)
      {
        foreach(var err in result.errors)
        {
          await Console.Error.WriteLineAsync(err.ToString());
          if(!string.IsNullOrEmpty(err.stack_trace))
            await Console.Error.WriteLineAsync(err.stack_trace);
          await Console.Error.WriteLineAsync("==========");
        }
      }

      throw new CompileErrorsException(result.errors);
    }

    var ms = new MemoryStream(File.ReadAllBytes(conf.proj.result_file));
    if(show_bytes || Environment.GetEnvironmentVariable("BHL_SHOW_BYTES") == "1")
    {
      var ml = new ModuleLoader(conf.ts, ms);
      foreach(var file in conf.files)
      {
        var module = conf.proj.inc_path.FilePath2ModuleName(file);
        var loaded = ml.Load(module, conf.ts);
        Console.WriteLine("=====================");
        Console.WriteLine(loaded.file_path);
        Dump(loaded);
      }
    }

    return ms;
  }

  public static Task<Stream> CompileFiles(List<string> files, Action<Types> ts_fn = null,
    bool use_cache = false, bool show_bytes = false,
    int max_threads = 1, CompilationExecutor executor = null)
  {
    return CompileFiles(
      MakeCompileConf(files, ts_fn, use_cache: use_cache, max_threads: max_threads),
      executor: executor, show_bytes: show_bytes
      );
  }

  public static Task<Stream> CompileFiles(
    Dictionary<string, string> file2src, Action<Types> ts_fn = null,
    bool use_cache = false, int max_threads = 1,
    bool clean_dir = true, CompilationExecutor executor = null, bool show_bytes = false)
  {
    return CompileFiles(
      MakeFiles(file2src, clean_dir),
      ts_fn, use_cache: use_cache, max_threads: max_threads,
      executor: executor, show_bytes: show_bytes);
  }

  public static Task<Stream> CompileFiles(CompileConf conf, CompilationExecutor executor = null, bool show_bytes = false)
  {
    return CompileFiles(executor ?? new CompilationExecutor(), conf, show_bytes: show_bytes);
  }

  public bhl.ModuleDeclared Compile(
    string bhl,
    Action<Types> ts_fn = null,
    bool show_ast = false,
    bool show_bytes = false,
    bool show_parse_tree = false,
    HashSet<string> defines = null,
    bool add_debug_info = false
  )
  {
    return Compile(
      bhl,
      out var ts,
      ts_fn,
      show_ast,
      show_bytes,
      show_parse_tree,
      defines,
      add_debug_info);
  }

  public bhl.ModuleDeclared Compile(
    string bhl,
    out Types ts,
    Action<Types> ts_fn = null,
    bool show_ast = false,
    bool show_bytes = false,
    bool show_parse_tree = false,
    HashSet<string> defines = null,
    bool add_debug_info = false
  )
  {
    ts = new Types();
    ts_fn?.Invoke(ts);

    var proc = Parse(
      bhl,
      ts,
      show_ast: show_ast,
      show_parse_tree: show_parse_tree,
      throw_errors: true,
      defines: defines
    );

    var c = new ModuleCompiler(proc.result);
    c.add_debug_info = add_debug_info;
    var result = c.Compile();
    if(show_bytes || Environment.GetEnvironmentVariable("BHL_SHOW_BYTES") == "1")
      Dump(c);
    return result;
  }

  public ANTLR_Processor Parse(
    string bhl,
    Types ts,
    bool show_ast = false,
    bool show_parse_tree = false,
    bool throw_errors = false,
    HashSet<string> defines = null
  )
  {
    var mdl = new bhl.ModuleDeclared(TestModuleName);
    var proc = ANTLR_Processor.ParseAndMakeProcessor(
      mdl,
      new FileImports(),
      bhl.ToStream(),
      ts,
      CompileErrorsHub.MakeEmpty(),
      defines,
      out var preproc_parsed
    );

    if(show_parse_tree || Environment.GetEnvironmentVariable("BHL_SHOW_PARSE_TREE") == "1")
    {
      if(preproc_parsed != null)
      {
        Console.WriteLine("<PREPROC>");
        Console.WriteLine(preproc_parsed);
        Console.WriteLine("</PREPROC>");
      }

      Console.WriteLine(proc.parsed);
    }

    var proc_bundle = new ProjectCompilationStateBundle(ts);
    proc_bundle.file2proc = new Dictionary<string, ANTLR_Processor>() { { TestModuleName, proc } };
    proc_bundle.file2cached = null;
    ANTLR_Processor.ProcessAll(proc_bundle);

    if(show_ast || Environment.GetEnvironmentVariable("BHL_SHOW_AST") == "1")
      AST_Dumper.Dump(proc.result.ast);

    if(throw_errors && proc.result.errors.Count > 0)
      throw new CompileErrorsException(proc.result.errors);

    return proc;
  }

  public static string ByteArrayToString(byte[] ba)
  {
    var hex = new StringBuilder(ba.Length * 2);
    foreach(byte b in ba)
      hex.AppendFormat("{0:x2}", b);
    return hex.ToString();
  }

  public static void AssertEqual(byte[] a, byte[] b)
  {
    bool equal = true;
    string cmp = "";
    for(int i = 0; i < (a.Length > b.Length ? a.Length : b.Length); i++)
    {
      string astr = "";
      if(i < a.Length)
        astr = string.Format("{0:x2}", a[i]);

      string bstr = "";
      if(i < b.Length)
        bstr = string.Format("{0:x2}", b[i]);

      cmp += string.Format("{0:x2}", i) + " " + astr + " | " + bstr;

      if(astr != bstr)
      {
        equal = false;
        cmp += " !!!";
      }

      cmp += "\n";
    }

    if(!equal)
    {
      Console.WriteLine(cmp);
      throw new Exception("Assertion failed: bytes not equal");
    }
  }

  public static void Print(ModuleCompiler c)
  {
    var bs = c.Compile().compiled.bytecode;
    ModuleCompiler.Definition op = null;
    int op_size = 0;

    for(int i = 0; i < bs.Length; i++)
    {
      string str = string.Format("0x{0:x2}", bs[i]);
      if(op != null)
      {
        --op_size;
        if(op_size == 0)
          op = null;
      }
      else
      {
        op = ModuleCompiler.LookupOpcode((Opcodes)bs[i]);
        op_size = ModuleCompiler.PredictOpcodeSize(op, bs, i);
        str += "(" + op.name.ToString() + ")";
        if(op_size == 0)
          op = null;
      }

      Console.WriteLine(string.Format("{0:x2}", i) + " " + str);
    }

    Console.WriteLine("============");
  }

  public static void AssertEqual(ModuleCompiler ca, ModuleCompiler cb)
  {
    AssertEqual(ca.Compile(), cb.Compile());
  }

  public static void AssertEqual(bhl.ModuleDeclared ca, ModuleCompiler cb)
  {
    AssertEqual(ca, cb.Compile());
  }

  public static void AssertEqual(bhl.ModuleDeclared ca, bhl.ModuleDeclared cb)
  {
    string cmp;

    if(!CompareCode(ca.compiled.initcode, cb.compiled.initcode, out cmp))
    {
      Console.WriteLine(cmp);
      throw new Exception("Assertion failed: init bytes not equal");
    }

    if(!CompareCode(ca.compiled.bytecode, cb.compiled.bytecode, out cmp))
    {
      Console.WriteLine(cmp);
      throw new Exception("Assertion failed: bytes not equal");
    }
  }

  static void Dump(ModuleCompiler c)
  {
    Dump(c.Compile());
  }

  static void Dump(ModuleDeclared module)
  {
    if(module.compiled?.initcode?.Length > 0)
    {
      Console.WriteLine("=== INIT ===");
      ModuleCompiler.Dump(module.compiled.initcode);
    }

    Console.WriteLine("=== CODE ===");
    ModuleCompiler.Dump(module.compiled.bytecode);
  }

  static bool CompareCode(byte[] a, byte[] b, out string cmp)
  {
    ModuleCompiler.Definition aop = null;
    int aop_size = 0;
    ModuleCompiler.Definition bop = null;
    int bop_size = 0;

    bool equal = true;
    cmp = "";
    var lens = new List<int>();
    int max_len = 0;
    for(int i = 0; i < (a?.Length > b?.Length ? a?.Length : b?.Length); i++)
    {
      string astr = "";
      if(i < a?.Length)
      {
        astr = string.Format("0x{0:x2} {0}", a[i]);
        if(aop != null)
        {
          --aop_size;
          if(aop_size == 0)
            aop = null;
        }
        else
        {
          aop = ModuleCompiler.LookupOpcode((Opcodes)a[i]);
          aop_size = ModuleCompiler.PredictOpcodeSize(aop, a, i);
          astr += "(" + aop.name.ToString() + ")";
          if(aop_size == 0)
            aop = null;
        }
      }

      string bstr = "";
      if(i < b?.Length)
      {
        bstr = string.Format("0x{0:x2} {0}", b[i]);
        if(bop != null)
        {
          --bop_size;
          if(bop_size == 0)
            bop = null;
        }
        else
        {
          bop = ModuleCompiler.LookupOpcode((Opcodes)b[i]);
          bop_size = ModuleCompiler.PredictOpcodeSize(bop, b, i);
          bstr += "(" + bop.name.ToString() + ")";
          if(bop_size == 0)
            bop = null;
        }
      }

      lens.Add(astr.Length);
      if(astr.Length > max_len)
        max_len = astr.Length;
      cmp += string.Format("{0,2}", i) + " " + astr + "{fill" + lens.Count + "} | " + bstr;

      if(a?.Length <= i || b?.Length <= i || a[i] != b[i])
      {
        equal = false;
        cmp += " <============== actual vs expected";
      }

      cmp += "\n";
    }

    for(int i = 1; i <= lens.Count; ++i)
    {
      cmp = cmp.Replace("{fill" + i + "}", new String(' ', max_len - lens[i - 1]));
    }

    return equal;
  }
}
