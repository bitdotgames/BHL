using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class TestReload : BHL_TestBase
{
  //NOTE: mirrors MakeVM(ModuleDeclared,...) - total_gvars_num etc. is only
  //      finalized after a ToStream/FromStream round trip
  ModuleDeclared CompileModule(string bhl, Types ts, string name = "test")
  {
    var proc = Parse(bhl, ts, throw_errors: true);
    var raw = new ModuleCompiler(proc.result).Compile();
    raw.name = name;

    var ms = new MemoryStream();
    raw.ToStream(ms);
    return ModuleDeclared.FromStream(ts, new MemoryStream(ms.GetBuffer()));
  }

  [Fact]
  public void TestReloadNewCallsUseNewVersion()
  {
    var ts = new Types();

    var declV1 = CompileModule(@"
    func int calc()
    {
      return 1
    }
    ", ts);
    var vm = new VM(ts);
    vm.LoadModule(new Module(declV1));

    Assert.Equal(1, Execute(vm, "calc").Stack.Pop().num);

    var declV2 = CompileModule(@"
    func int calc()
    {
      return 2
    }
    ", ts);
    vm.Reload(new Module(declV2));

    Assert.Equal(2, Execute(vm, "calc").Stack.Pop().num);
  }

  [Fact]
  public void TestReloadPreservesMatchingGlobalVar()
  {
    var ts = new Types();

    var declV1 = CompileModule(@"
    int counter = 0

    func void bump()
    {
      counter += 1
    }

    func int get_counter()
    {
      return counter
    }
    ", ts);
    var vm = new VM(ts);
    vm.LoadModule(new Module(declV1));

    Execute(vm, "bump");
    Execute(vm, "bump");
    Assert.Equal(2, Execute(vm, "get_counter").Stack.Pop().num);

    var declV2 = CompileModule(@"
    int counter = 0

    func void bump()
    {
      counter += 10
    }

    func int get_counter()
    {
      return counter
    }
    ", ts);
    var report = vm.Reload(new Module(declV2));

    var counter_entry = report.globals.Find(g => g.name == "counter");
    Assert.NotNull(counter_entry);
    Assert.True(counter_entry.migrated);

    Assert.Equal(2, Execute(vm, "get_counter").Stack.Pop().num);

    Execute(vm, "bump");
    Assert.Equal(12, Execute(vm, "get_counter").Stack.Pop().num);
  }

  [Fact]
  public void TestReloadResetsGlobalVarOnTypeChange()
  {
    var ts = new Types();

    var declV1 = CompileModule(@"
    int flag = 0
    ", ts);
    var vm = new VM(ts);
    vm.LoadModule(new Module(declV1));

    var declV2 = CompileModule(@"
    string flag = ""new""

    func string get_flag()
    {
      return flag
    }
    ", ts);
    var report = vm.Reload(new Module(declV2));

    var flag_entry = report.globals.Find(g => g.name == "flag");
    Assert.NotNull(flag_entry);
    Assert.False(flag_entry.migrated);

    Assert.Equal("new", Execute(vm, "get_flag").Stack.Pop().str);
  }

  [Fact]
  public void TestReloadKeepsInFlightFiberOnOldCode()
  {
    var ts = new Types();

    var declV1 = CompileModule(@"
    coro func int runner()
    {
      yield()
      return 1
    }
    ", ts);
    var vm = new VM(ts);
    vm.LoadModule(new Module(declV1));

    var fiber1 = vm.Start("runner");
    //NOTE: suspends right at yield()
    Assert.True(vm.Tick());

    var declV2 = CompileModule(@"
    coro func int runner()
    {
      yield()
      return 2
    }
    ", ts);
    vm.Reload(new Module(declV2));

    //NOTE: fiber1 resumes and finishes against the *old* module it started on
    Assert.False(vm.Tick());
    Assert.Equal(1, fiber1.Stack.Pop().num);

    //NOTE: any new call resolves to the new version
    var fiber2 = vm.Start("runner");
    Assert.True(vm.Tick());
    Assert.False(vm.Tick());
    Assert.Equal(2, fiber2.Stack.Pop().num);
  }

  [Fact]
  public void TestReloadThrowsWhenModuleNotLoaded()
  {
    var ts = new Types();
    var vm = new VM(ts);

    var decl = CompileModule(@"func void foo() { }", ts, name: "nope");

    Assert.Throws<Exception>(() => vm.Reload(new Module(decl)));
  }

  [Fact]
  public async Task TestReloadedImportPropagatesOnlyAfterRelink()
  {
    string libV1 = @"
    func int lib_calc()
    {
      return 1
    }
    ";

    string mainSrc = @"
    import ""lib""

    func int main_calc()
    {
      return lib_calc()
    }
    ";

    CleanTestDir();
    var files = new List<string>();
    var lib_path = TestDirPath() + "/lib.bhl";
    NewTestFile("lib.bhl", libV1, ref files);
    NewTestFile("main.bhl", mainSrc, ref files);

    var conf = MakeCompileConf(files, max_threads: 1);

    var loader = new ModuleLoader(conf.ts, await CompileFiles(conf));
    var vm = new VM(conf.ts, loader);
    vm.LoadModule("main");

    Assert.Equal(1, Execute(vm, "main_calc").Stack.Pop().num);

    File.WriteAllText(lib_path, @"
    func int lib_calc()
    {
      return 2
    }
    ");

    var lib_conf = MakeCompileConf(new List<string>() { lib_path }, max_threads: 1);
    lib_conf.ts = conf.ts;
    var lib_loader = new ModuleLoader(lib_conf.ts, await CompileFiles(lib_conf));
    var declLibV2 = lib_loader.Load("lib", lib_conf.ts);

    vm.Reload(new Module(declLibV2));

    //NOTE: not relinked yet, "main" still calls old "lib"
    Assert.Equal(1, Execute(vm, "main_calc").Stack.Pop().num);

    vm.RelinkImports("lib");

    //NOTE: "main" picks up new "lib" with no recompilation of its own
    Assert.Equal(2, Execute(vm, "main_calc").Stack.Pop().num);
  }

  [Fact]
  public void TestMigrateInstancePreservesFieldsAndUsesNewMethods()
  {
    var ts = new Types();

    var declV1 = CompileModule(@"
    class Unit
    {
      int health

      func int get_health()
      {
        return this.health
      }

      func int tick()
      {
        return 1
      }
    }

    func Unit make_unit()
    {
      Unit u = new Unit
      u.health = 42
      return u
    }
    ", ts);

    var vm = new VM(ts);
    vm.LoadModule(new Module(declV1));

    var unit_val = Execute(vm, "make_unit").Stack.Pop();
    var old_class = unit_val.type;

    var declV2 = CompileModule(@"
    class Unit
    {
      int health
      int level

      func int get_health()
      {
        return this.health
      }

      func int get_level()
      {
        return this.level
      }

      func int tick()
      {
        return 2
      }
    }

    func int call_tick(Unit u)
    {
      return u.tick()
    }

    func int call_get_health(Unit u)
    {
      return u.get_health()
    }

    func int call_get_level(Unit u)
    {
      return u.get_level()
    }
    ", ts);

    vm.Reload(new Module(declV2));

    //NOTE: Reload() alone doesn't touch already-existing instances
    Assert.Same(old_class, unit_val.type);

    vm.MigrateInstance(ref unit_val);

    Assert.NotSame(old_class, unit_val.type);

    //NOTE: passing a Val as a call arg transfers ownership (same convention as
    //      ValList.Add) - retain before each reuse since we keep calling with it
    unit_val.RetainData();
    Assert.Equal(2, Execute(vm, "call_tick", unit_val).Stack.Pop().num);
    unit_val.RetainData();
    Assert.Equal(42, Execute(vm, "call_get_health", unit_val).Stack.Pop().num);
    unit_val.RetainData();
    Assert.Equal(0, Execute(vm, "call_get_level", unit_val).Stack.Pop().num);

    unit_val.ReleaseData();
  }

  [Fact]
  public void TestReloadModuleWithStaticField()
  {
    var ts = new Types();

    string bhl = @"
    class Foo {
      static int x
    }

    int counter = 10

    func int bump()
    {
      Foo.x += 1
      counter += 1
      return counter * 10 + Foo.x
    }
    ";

    var vm = new VM(ts);
    vm.LoadModule(new Module(CompileModule(bhl, ts)));
    Assert.Equal(111, Execute(vm, "bump").Stack.Pop().num);

    var report = vm.Reload(new Module(CompileModule(bhl, ts)));
    Assert.Equal(2, report.globals.Count);
    Assert.True(report.globals[0].migrated);
    Assert.True(report.globals[1].migrated);

    Assert.Equal(122, Execute(vm, "bump").Stack.Pop().num);
  }

  [Fact]
  public async Task TestReloadChangedClassNeedsReloadOfItsImporter()
  {
    string mainSrc = @"
    import ""lib""

    func int test()
    {
      var f = new Foo
      any made = make()
      f.x = 10
      return f.val() * 1000 + ((Foo)made).val() * 100 + f.x + (made is Foo ? 1 : 0)
    }
    ";

    CleanTestDir();
    var files = new List<string>();
    var lib_path = TestDirPath() + "/lib.bhl";
    NewTestFile("lib.bhl", @"
    class Foo {
      int x
      func int val() { return 1 }
    }
    func Foo make() { return new Foo }
    ", ref files);
    NewTestFile("main.bhl", mainSrc, ref files);

    var conf = MakeCompileConf(files, max_threads: 1);

    var vm = new VM(conf.ts, new ModuleLoader(conf.ts, await CompileFiles(conf)));
    vm.LoadModule("main");
    Assert.Equal(1111, Execute(vm, "test").Stack.Pop().num);

    File.WriteAllText(lib_path, @"
    class Foo {
      func int val() { return 2 }
      int pad
      int x
    }
    func Foo make() { return new Foo }
    ");

    var conf2 = MakeCompileConf(files, max_threads: 1);
    conf2.ts = conf.ts;
    var loader2 = new ModuleLoader(conf2.ts, await CompileFiles(conf2));

    vm.Reload(new Module(loader2.Load("lib", null)));
    vm.RelinkImports("lib");
    //NOTE: "main" holds the old Foo and its members' indexes until it's reloaded itself
    vm.Reload(new Module(loader2.Load("main", null)));

    Assert.Equal(2211, Execute(vm, "test").Stack.Pop().num);
  }

  [Fact]
  public async Task TestReloadReportsImportersHoldingOldTypes()
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("types.bhl", @"
    class Foo { }
    ", ref files);
    NewTestFile("funcs.bhl", @"
    func int calc() { return 1 }
    ", ref files);
    NewTestFile("main.bhl", @"
    import ""types""
    import ""funcs""

    func int test()
    {
      var f = new Foo
      return calc()
    }
    ", ref files);
    NewTestFile("other.bhl", @"
    import ""funcs""

    func int other() { return calc() }
    ", ref files);

    var conf = MakeCompileConf(files, max_threads: 1);

    var loader = new ModuleLoader(conf.ts, await CompileFiles(conf));
    var vm = new VM(conf.ts, loader);
    vm.LoadModule("main");
    vm.LoadModule("other");

    Assert.Empty(vm.Reload(new Module(loader.Load("funcs", null))).stale_importers);
    Assert.Equal(new[] {"main"}, vm.Reload(new Module(loader.Load("types", null))).stale_importers);
    Assert.Empty(vm.Reload(new Module(loader.Load("main", null))).stale_importers);
  }

  //one of several versions of a module and its importer
  async Task<ModuleLoader> CompileVersion(Types ts, string lib, string main)
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("lib.bhl", lib, ref files);
    NewTestFile("main.bhl", main, ref files);
    var conf = MakeCompileConf(files, max_threads: 1);
    conf.ts = ts;
    return new ModuleLoader(ts, await CompileFiles(conf));
  }

  const string RelinkMain = @"
    import ""lib""
    func int test() {
      func int() ptr = a
      return a() * 100 + b() * 10 + ptr()
    }
  ";

  [Fact]
  public async Task TestRelinkFindsAFunctionAtAnotherIndex()
  {
    var ts = new Types();
    var v1 = await CompileVersion(ts, "func int a() { return 1 }\n func int b() { return 2 }", RelinkMain);
    var vm = new VM(ts, v1);
    vm.LoadModule("main");
    Assert.Equal(121, Execute(vm, "test").Stack.Pop().num);

    var v2 = await CompileVersion(ts, "func int b() { return 4 }\n func int c() { return 9 }\n func int a() { return 3 }", RelinkMain);
    vm.Reload(new Module(v2.Load("lib", null)));
    vm.RelinkImports("lib");
    Assert.Equal(343, Execute(vm, "test").Stack.Pop().num);
  }

  [Fact]
  public async Task TestImporterReloadedBeforeItsImport()
  {
    var ts = new Types();
    var vm = new VM(ts, await CompileVersion(ts, "func int a() { return 1 }\n func int b() { return 2 }", RelinkMain));
    vm.LoadModule("main");

    var v2 = await CompileVersion(ts, "func int b() { return 4 }\n func int a() { return 3 }", RelinkMain);
    vm.Reload(new Module(v2.Load("main", null)));
    Assert.Equal(121, Execute(vm, "test").Stack.Pop().num);
    vm.Reload(new Module(v2.Load("lib", null)));
    vm.RelinkImports("lib");
    Assert.Equal(343, Execute(vm, "test").Stack.Pop().num);
  }

  [Fact]
  public async Task TestRelinkKeepsAFunctionWhichIsGoneOrTakesOtherArgs()
  {
    var ts = new Types();
    var vm = new VM(ts, await CompileVersion(ts, "func int a() { return 1 }\n func int b() { return 2 }", RelinkMain));
    vm.LoadModule("main");

    var v2 = await CompileVersion(ts, "func int a(int k) { return k }", "import \"lib\"\n func int test() { return a(7) }");

    vm.Reload(new Module(v2.Load("lib", null)));
    vm.RelinkImports("lib");
    Assert.Equal(121, Execute(vm, "test").Stack.Pop().num);

    vm.Reload(new Module(v2.Load("main", null)));
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
  }

  [Fact]
  public async Task TestImporterReloadedBeforeItsImportHasANewFunction()
  {
    var ts = new Types();
    var vm = new VM(ts, await CompileVersion(ts, "func int a() { return 1 }\n func int b() { return 2 }", RelinkMain));
    vm.LoadModule("main");

    var v2 = await CompileVersion(ts, "func int c(int k) { return k }",
      "import \"lib\"\n func int test() { return c(7) }\n func int test_ptr() { func int(int) p = c\n return p(8) }");
    vm.Reload(new Module(v2.Load("main", null)));
    foreach(var func in new[] {"test", "test_ptr"})
    {
      Assert.Contains("which module 'lib' doesn't have", Assert.Throws<VM.Error>(() => Execute(vm, func)).InnerException.Message);
      //the failed fiber must not be ticked again
      vm.Stop();
    }

    vm.Reload(new Module(v2.Load("lib", null)));
    vm.RelinkImports("lib");
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
    Assert.Equal(8, Execute(vm, "test_ptr").Stack.Pop().num);
  }

  [Fact]
  public async Task TestReloadOfMutualImportsWithNewFunctions()
  {
    var ts = new Types();
    var vm = new VM(ts, await CompileVersion(ts,
      "import \"main\"\n func int a() { return 1 }",
      "import \"lib\"\n func int b() { return 2 }\n func int test() { return a() }"));
    vm.LoadModule("main");
    Assert.Equal(1, Execute(vm, "test").Stack.Pop().num);

    var v2 = await CompileVersion(ts,
      "import \"main\"\n func int a2() { return b2() + 1 }",
      "import \"lib\"\n func int b2() { return 5 }\n func int test() { return a2() }");
    foreach(var name in new[] {"main", "lib"})
    {
      vm.Reload(new Module(v2.Load(name, null)));
      vm.RelinkImports(name);
    }
    Assert.Equal(6, Execute(vm, "test").Stack.Pop().num);
  }

  [Fact]
  public async Task TestMutualImportsLink()
  {
    var ts = new Types();
    var vm = new VM(ts, await CompileVersion(ts,
      "import \"main\"\n func int a(int n) { return n == 0 ? 5 : b(n - 1) }",
      "import \"lib\"\n func int b(int n) { return a(n) + 1 }\n func int test() { return a(2) }"));
    vm.LoadModule("main");
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
  }
}
