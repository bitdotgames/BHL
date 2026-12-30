using System;
using System.Text;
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
}
