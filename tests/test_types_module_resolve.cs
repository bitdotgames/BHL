using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using Xunit;

// Regression coverage for Types.ResolveNamedByPath not searching registered modules
public class TestTypesModuleResolve : BHL_TestBase
{
  static string MakeTempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "bhl_types_module_resolve_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  [Fact]
  public void ResolveNamedByPathFindsSymbolInRegisteredModule()
  {
    var types = new Types();

    var module = new ModuleDeclared(":testmod");
    var ns = module.ns.Nest("testmod");
    var inner = new ClassSymbolNative(new Origin(), "Inner", typeof(object));
    ns.Define(inner);
    inner.Setup();
    types.RegisterModule(module);

    var proxy = types.T("testmod.Inner");
    Assert.Same(inner, proxy.Get());
  }

  //NOTE: module name and nested namespace name are unrelated here on purpose
  [Fact]
  public void ResolveNamedByPathDoesNotDependOnModuleNameMatchingNamespaceName()
  {
    var types = new Types();

    var module = new ModuleDeclared(":completely_unrelated_module_name");
    var ns = module.ns.Nest("whatever");
    var inner = new ClassSymbolNative(new Origin(), "Inner", typeof(object));
    ns.Define(inner);
    inner.Setup();
    types.RegisterModule(module);

    var proxy = types.T("whatever.Inner");
    Assert.Same(inner, proxy.Get());
  }

  //NOTE: TArr/TMap bottom out in the same self.T(name) -> ResolveNamedByPath path for any
  //      name-based element/key/value type argument, so they're fixed by the same change
  [Fact]
  public void TArrAndTMapResolveElementTypeFromRegisteredModule()
  {
    var types = new Types();

    var module = new ModuleDeclared(":testmod");
    var ns = module.ns.Nest("testmod");
    var inner = new ClassSymbolNative(new Origin(), "Inner", typeof(object));
    ns.Define(inner);
    inner.Setup();
    types.RegisterModule(module);

    var arr_proxy = types.TArr("testmod.Inner");
    Assert.IsType<GenericArrayTypeSymbol>(arr_proxy.Get());

    var map_proxy = types.TMap("string", "testmod.Inner");
    Assert.IsType<GenericMapTypeSymbol>(map_proxy.Get());
  }

  [Fact]
  public async Task ScriptedBindingCrossReferenceToOwnModuleResolves()
  {
    var dir = MakeTempDir();
    try
    {
      //NOTE: mirrors UnityBindings.bhl's shape - cross-references its own module via types.T
      File.WriteAllText(Path.Combine(dir, "bindings.bhl"), @"
import "":std:symbols""
func RegisterBindings(std.symbols.Types types) {
  var module = std.symbols.NewModuleDeclared("":testmod"")
  var ns = module.ns.Nest(""testmod"")

  var inner = std.symbols.NewClassSymbolNative(""Inner"", null, false)
  ns.Define(inner)
  inner.Setup()

  var outer = std.symbols.NewClassSymbolNative(""Outer"", null, false)
  ns.Define(outer)
  outer.Define(std.symbols.NewFieldSymbol(""inner"", types.T(""testmod.Inner""), true, false))
  outer.Setup()

  types.RegisterModule(module)
}
");
      File.WriteAllText(Path.Combine(dir, "main.bhl"), @"
import "":testmod""
class Foo {
  testmod.Outer outer
}
func float test() {
  Foo f = new Foo
  testmod.Inner x = f.outer.inner
  return 0
}
");

      var proj = new ProjectConf();
      proj.src_dirs.Add(dir);
      proj.module_fmt = ModuleBinaryFormat.FMT_BIN;
      proj.result_file = Path.Combine(dir, "result.bin");
      proj.tmp_dir = Path.Combine(dir, "cache");
      proj.error_file = Path.Combine(dir, "error.log");
      proj.use_cache = false;
      proj.verbosity = 0;
      proj.bindings.Add(new BindingsEntryConf
      {
        sources = new List<string> { Path.Combine(dir, "bindings.bhl") }
      });
      proj.Setup();

      var conf = new CompileConf();
      conf.ts = new Types();
      conf.logger = new Logger(0, new ConsoleLogger());
      conf.proj = proj;
      conf.files = BuildUtils.NormalizeFilePaths(new List<string> { Path.Combine(dir, "main.bhl") });
      conf.bindings = proj.LoadBindings();

      var executor = new CompilationExecutor();
      var result = await executor.Exec(conf);

      Assert.Empty(result.errors);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  //NOTE: a Types is shared by the compile threads and so are the ProxyType instances it
  //      interns (Types._proxy_cache), so resolution races. Nulling 'resolver' on resolve
  //      used to race with another thread about to dereference it
  [Fact]
  public void InternedProxyResolvesSafelyFromManyThreads()
  {
    const int rounds = 40;
    const int n = 8;

    for(int round = 0; round < rounds; ++round)
    {
      var types = new Types();
      var module = new ModuleDeclared(":testmod");
      var ns = module.ns.Nest("testmod");
      var inner = new ClassSymbolNative(new Origin(), "Inner", typeof(object));
      ns.Define(inner);
      inner.Setup();
      types.RegisterModule(module);

      //NOTE: a single shared instance, exactly what each compile thread gets handed
      var proxy = types.T("testmod.Inner");

      var results = new IType[n];
      var errors = new Exception[n];
      var threads = new System.Threading.Thread[n];

      using(var barrier = new System.Threading.Barrier(n))
      {
        for(int i = 0; i < n; ++i)
        {
          int idx = i;
          threads[idx] = new System.Threading.Thread(() =>
          {
            try
            {
              barrier.SignalAndWait();
              results[idx] = proxy.Get();
            }
            catch(Exception e)
            {
              errors[idx] = e;
            }
          });
          threads[idx].Start();
        }

        for(int i = 0; i < n; ++i)
          threads[i].Join();
      }

      for(int i = 0; i < n; ++i)
      {
        Assert.True(errors[i] == null, $"round {round} thread {i} threw: {errors[i]}");
        Assert.Same(inner, results[i]);
      }
    }
  }

  [Fact]
  public void TestUnresolvedProxiesAreEqualOnlyByPath()
  {
    var ts = new Types();

    Assert.False(new ProxyType(ts, "Nope1").Equals(new ProxyType(ts, "Nope2")));
    Assert.True(new ProxyType(ts, "Nope1").Equals(new ProxyType(new Types(), "Nope1")));
    Assert.True(new ProxyType().Equals(new ProxyType()));
  }

  [Fact]
  public void TestProxyKeepsItsPathAsWrittenOnceResolved()
  {
    var ts = new Types();
    var ns = ts.ns.Nest("fns");
    ns.Define(new ClassSymbolNative(new Origin(), "Item", typeof(object)));

    var proxy = new ProxyType(ns, "Item");
    Assert.NotNull(proxy.Get());
    Assert.Equal("Item", proxy.path.ToString());
    Assert.Equal("fns.Item", proxy.ToString());
    Assert.True(proxy.Equals(new ProxyType(ts, "fns.Item")));

    Assert.Equal(proxy.GetHashCode(), new ProxyType(ts, "fns.Item").GetHashCode());
    Assert.Equal(proxy.GetHashCode(), new ProxyType(proxy.Get()).GetHashCode());
  }

  [Fact]
  public void TestProxyHashIsTheSameOnceItsTypeIsDeclared()
  {
    var ts = new Types();
    var ns = ts.ns.Nest("fns");

    var proxy = new ProxyType(ns, "Item");
    var seen = new HashSet<ProxyType>() { proxy };
    int hash = proxy.GetHashCode();
    Assert.Null(proxy.Get());

    ns.Define(new ClassSymbolNative(new Origin(), "Item", typeof(object)));

    Assert.NotNull(proxy.Get());
    Assert.Equal(hash, proxy.GetHashCode());
    Assert.Contains(proxy, seen);
    Assert.Contains(new ProxyType(ts, "fns.Item"), seen);
  }

  [Fact]
  public void TestNativeFuncDefinedInSeveralTypesIsIndexedInEach()
  {
    var fn = new FuncSymbolNative(new Origin(), "foo", Types.Void, (VM.ExecState exec, FuncArgsInfo args_info) => null);
    var other = new FuncSymbolNative(new Origin(), "other", Types.Void, (VM.ExecState exec, FuncArgsInfo args_info) => null);

    var ts1 = new Types();
    Assert.Equal(-1, ts1.module.nfunc_index.IndexOf(fn));
    ts1.ns.Define(fn);
    int idx1 = fn.module_idx;

    var ts2 = new Types();
    ts2.ns.Define(other);
    ts2.ns.Define(fn);
    Assert.Equal(idx1 + 1, ts2.module.nfunc_index.IndexOf(fn));
    Assert.Equal(idx1, ts1.module.nfunc_index.IndexOf(fn));

    int count = ts1.module.nfunc_index.Count;
    ts1.module.nfunc_index.Index(fn);
    Assert.Equal(count, ts1.module.nfunc_index.Count);
  }

  [Fact]
  public void TestModuleListsEachNativeFuncItUsesOnce()
  {
    static void Bind(Types ts, bool with_bar)
    {
      FuncSymbolNative Make(string name, int res) => new FuncSymbolNative(new Origin(), name, Types.Int,
        (VM.ExecState exec, FuncArgsInfo args_info) => { exec.stack.Push(res); return null; });

      ts.ns.Define(Make("foo", 1));
      var m = new ModuleDeclared(":test:mod");
      m.ns.Nest("mod").Define(Make("unused", 100));
      if(with_bar)
        m.ns.Nest("mod").Define(Make("bar", 20));
      ts.RegisterModule(m);
    }

    string bhl = @"
    import "":test:mod""
    func int test()
    {
      func int() ptr = mod.bar
      return foo() + mod.bar() + foo() + ptr()
    }
    ";

    var c = Compile(bhl, ts => Bind(ts, with_bar: true));
    Assert.Equal(2, c.compiled.native_funcs.Count);

    var vm = MakeVM(c, ts => Bind(ts, with_bar: true));
    Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    var e = Assert.Throws<Exception>(() => MakeVM(c, ts => Bind(ts, with_bar: false)));
    Assert.Contains("other native bindings: no function #1 in module ':test:mod'", e.Message);
  }
}
