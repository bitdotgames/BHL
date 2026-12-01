using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What a native call costs the VM. Two questions, which want different measurements:
//the overhead of one call (NativeCallLoop against EmptyLoop, divided by CALLS), and
//whether pushing work into a native pays (FibNative against FibScript)
public class BenchNativeCall : BHL_TestBase
{
  const int FIB = 15;
  const int CALLS = 1000;

  VM vm;
  FuncSymbolScript fib_script;
  FuncSymbolScript fib_native;
  FuncSymbolScript call_loop;
  FuncSymbolScript empty_loop;
  FuncSymbolScript script_call_loop;

  public BenchNativeCall()
  {
    string test = @"
    func int fib(int x)
    {
      if(x == 0) {
        return 0
      } else {
        if(x == 1) {
          return 1
        } else {
          return fib(x - 1) + fib(x - 2)
        }
      }
    }

    func int fib_native(int x)
    {
      return nat_fib(x)
    }

    func int call_loop(int n)
    {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + nat_fib(1)
      }
      return s
    }

    func int empty_loop(int n)
    {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + 1
      }
      return s
    }

    func int one(int x)
    {
      return 1
    }

    func int script_call_loop(int n)
    {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + one(1)
      }
      return s
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }, ts => BindNatFib(ts)
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    vm.TryFindFuncAddr("fib", out var a1);
    fib_script = a1.fs;
    vm.TryFindFuncAddr("fib_native", out var a2);
    fib_native = a2.fs;
    vm.TryFindFuncAddr("call_loop", out var a3);
    call_loop = a3.fs;
    vm.TryFindFuncAddr("empty_loop", out var a4);
    empty_loop = a4.fs;
    vm.TryFindFuncAddr("script_call_loop", out var a5);
    script_call_loop = a5.fs;
  }

  static void BindNatFib(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "nat_fib", ts.T("int"),
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        int x = (int)exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewInt(fib(x)));
        return null;
      },
      new FuncArgSymbol("x", ts.T("int"))
    ));
  }

  static int fib(int x)
  {
    if(x == 0)
      return 0;
    if(x == 1)
      return 1;
    return fib(x - 1) + fib(x - 2);
  }

  [Benchmark(Baseline = true)]
  public void FibDotNet()
  {
    fib(FIB);
  }

  //the same work, reached through one native call from a script
  [Benchmark]
  public void FibNative()
  {
    vm.Execute(fib_native, FIB);
  }

  [Benchmark]
  public void FibScript()
  {
    vm.Execute(fib_script, FIB);
  }

  //CALLS native calls doing almost nothing - all overhead
  [Benchmark]
  public void NativeCallLoop()
  {
    vm.Execute(call_loop, CALLS);
  }

  //the same loop calling a BHL func instead, to compare the two kinds of call
  [Benchmark]
  public void ScriptCallLoop()
  {
    vm.Execute(script_call_loop, CALLS);
  }

  //the same loop without them: the difference over CALLS is one call
  [Benchmark]
  public void EmptyLoop()
  {
    vm.Execute(empty_loop, CALLS);
  }
}
