using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using bhl;
using Xunit;

//a host may catch an error of a script and go on using the VM
public class TestScriptError : BHL_TestBase
{
  Action<Types> Bind(StringBuilder log)
  {
    return ts =>
    {
      BindTrace(ts, log);
      ts.ns.Define(new FuncSymbolNative(new Origin(), "boom", Types.Void,
        (VM.ExecState exec, FuncArgsInfo args_info) => throw new Exception("boom")));
    };
  }

  const string Funcs = @"
    func int ok() { return 7 }

    func plain()
    {
      []int a = [1, 2]
      defer { trace(""D"") }
      boom()
    }

    func nested()
    {
      []int a = [1]
      defer { trace(""N"") }
      plain()
    }

    func in_defer()
    {
      []int a = [1]
      defer { boom() }
    }

    func lambda()
    {
      []int a = [1]
      func() {
        a.Add(2)
        boom()
      }()
    }

    coro func in_paral()
    {
      []int a = [1]
      defer { trace(""P"") }
      paral {
        yield suspend()
        {
          defer { trace(""B"") }
          yield()
          boom()
        }
      }
    }

    coro func late()
    {
      yield()
      plain()
    }
  ";

  [Theory]
  [InlineData("plain", "D")]
  [InlineData("nested", "DN")]
  [InlineData("in_defer", "")]
  [InlineData("lambda", "")]
  [InlineData("in_paral", "BP")]
  [InlineData("late", "D")]
  public void TestTickAfterAnError(string func, string defers)
  {
    var log = new StringBuilder();
    var vm = MakeVM(Funcs, Bind(log));

    var e = Assert.Throws<VM.Error>(() => Execute(vm, func));
    Assert.Equal("boom", e.InnerException.Message);
    Assert.False(vm.Tick());
    Assert.Equal(defers, log.ToString());

    Assert.Equal(7, Execute(vm, "ok").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("plain", "DDD")]
  [InlineData("nested", "DNDNDN")]
  [InlineData("in_defer", "")]
  public void TestExecuteAfterAnError(string func, string defers)
  {
    var log = new StringBuilder();
    var vm = MakeVM(Funcs, Bind(log));
    var fs = (FuncSymbolScript)vm.ResolveNamedByPath(func);

    for(int i = 0; i < 3; ++i)
    {
      Assert.Throws<VM.Error>(() => vm.Execute(fs));
      Assert.Equal(0, vm.ScriptExecutors[0].frames_count);
      Assert.Equal(7, vm.Execute((FuncSymbolScript)vm.ResolveNamedByPath("ok")).Pop().num);
    }
    Assert.Equal(defers, log.ToString());
    CommonChecks(vm);
  }

  [Fact]
  public void TestOtherFibersGoOnAfterAnError()
  {
    var log = new StringBuilder();
    var vm = MakeVM(@"
    func done() { trace(""0"") }
    coro func work(string s) {
      while(true) {
        trace(s)
        yield()
      }
    }
    func fail() { boom() }
    ", Bind(log));

    vm.Start("done");
    vm.Start("work", Val.NewStr("a"));
    vm.Start("fail");
    vm.Start("work", Val.NewStr("b"));

    Assert.Throws<VM.Error>(() => vm.Tick());
    Assert.Equal("0a", log.ToString());

    Assert.True(vm.Tick());
    Assert.Equal("0aab", log.ToString());
    Assert.True(vm.Tick());
    Assert.Equal("0aabab", log.ToString());

    vm.Stop();
    CommonChecks(vm);
  }

  //fails while 'fail' is set
  static Types MakeFlakyTypes(Func<bool> fail)
  {
    var ts = new Types();
    ts.ns.Define(new FuncSymbolNative(new Origin(), "flaky", Types.Int,
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        if(fail())
          throw new Exception("boom");
        exec.stack.Push(5);
        return null;
      }));
    var cl = new ClassSymbolNative(new Origin(), "Flaky",
      (VM.ExecState exec, ref Val v, IType type) =>
      {
        if(fail())
          throw new Exception("boom");
        v.SetObj(new object(), type);
      });
    ts.ns.Define(cl);
    cl.Setup();
    return ts;
  }

  async Task<ModuleLoader> CompileModules(Types ts, string lib, string main)
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("lib.bhl", lib, ref files);
    NewTestFile("main.bhl", main, ref files);
    NewTestFile("other.bhl", "[]int o = [3]\n func int other() { return o[0] }", ref files);
    var conf = MakeCompileConf(files, max_threads: 1);
    conf.ts = ts;
    return new ModuleLoader(ts, await CompileFiles(conf));
  }

  const string InitGlobal = "[]int a = [1, 5]\n []Flaky f = [new Flaky]\n func int lib() { return a[1] }";
  const string InitFunc = "[]int a = [1, 0]\n static func init() {\n a[1] = flaky()\n }\n func int lib() { return a[1] }";
  const string Main = "import \"lib\"\n []int m = [2]\n func int test() { return lib() + m[0] }";

  [Theory]
  [InlineData(InitGlobal)]
  [InlineData(InitFunc)]
  public async Task TestLoadModuleAfterAFailedInit(string lib)
  {
    bool fail = true;
    var ts = MakeFlakyTypes(() => fail);
    var vm = new VM(ts, await CompileModules(ts, lib, Main));

    for(int i = 0; i < 2; ++i)
    {
      Assert.Contains("boom", Assert.ThrowsAny<Exception>(() => vm.LoadModule("main")).ToString());
      Assert.Null(vm.FindModule("main"));
      Assert.Null(vm.FindModule("lib"));
    }

    Assert.True(vm.LoadModule("other"));
    Assert.Equal(3, Execute(vm, "other").Stack.Pop().num);

    fail = false;
    Assert.True(vm.LoadModule("main"));
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData(InitGlobal)]
  [InlineData(InitFunc)]
  public async Task TestReloadAfterAFailedInit(string lib)
  {
    bool fail = false;
    var ts = MakeFlakyTypes(() => fail);
    var loader = await CompileModules(ts, lib, Main);
    var vm = new VM(ts, loader);
    vm.LoadModule("main");
    var old = vm.FindModule("lib");

    fail = true;
    for(int i = 0; i < 2; ++i)
    {
      Assert.Contains("boom", Assert.ThrowsAny<Exception>(() => vm.Reload(new Module(loader.Load("lib", null)))).ToString());
      Assert.Same(old, vm.FindModule("lib"));
      Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
    }

    fail = false;
    vm.Reload(new Module(loader.Load("lib", null)));
    vm.RelinkImports("lib");
    Assert.NotSame(old, vm.FindModule("lib"));
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
  }
}
