using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;
using bhl.spike.clr;

//fib through each backend the same way: a Val goes in, a Val comes out. The older assorted
//bench calls the generated C# as a plain Func<long,long> and the VM through a fiber, which
//compares a C# call against running a program - this one asks both the same question
public class BenchFibBackends : BHL_TestBase
{
  const long N = 15;

  const string SRC = @"
  func int one()
  {
    return 1
  }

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
  ";

  VM bhl_vm;
  FuncSymbolScript bhl_fib;

  Func<long, long> gen_direct;
  Func<VM.ExecState, FuncArgsInfo, Coroutine> gen_seam;
  //NOTE: a seam with almost nothing behind it - tells a fixed cost of the crossing path
  //      apart from one that scales with the work
  Func<VM.ExecState, FuncArgsInfo, Coroutine> gen_seam_trivial;
  FuncArgsInfo seam_args0 = new FuncArgsInfo(0);
  VM.ExecState seam_exec;
  //NOTE: hoisted - a per iteration one would be timing the harness, not the crossing
  FuncArgsInfo seam_args = new FuncArgsInfo(1);

  static long HandFib(long x)
  {
    if(x == 0) return 0;
    if(x == 1) return 1;
    return HandFib(x - 1) + HandFib(x - 2);
  }

  public BenchFibBackends()
  {
    bhl_vm = MakeVM(new Dictionary<string, string>() { {"test.bhl", SRC} })
      .GetAwaiter().GetResult();
    bhl_vm.LoadModule("test");
    bhl_vm.TryFindFuncAddr("fib", out var addr);
    bhl_fib = addr.fs;

    var ts = new Types();
    var res = Parse(SRC, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, vm_seam: true);
    var t = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(t, ts, res.module.ns);

    gen_direct = (Func<long, long>)t.GetMethod("fib")
      .CreateDelegate(typeof(Func<long, long>));
    gen_seam = (Func<VM.ExecState, FuncArgsInfo, Coroutine>)t.GetMethod("__vm_fib")
      .CreateDelegate(typeof(Func<VM.ExecState, FuncArgsInfo, Coroutine>));

    gen_seam_trivial = (Func<VM.ExecState, FuncArgsInfo, Coroutine>)t.GetMethod("__vm_one")
      .CreateDelegate(typeof(Func<VM.ExecState, FuncArgsInfo, Coroutine>));

    seam_exec = new VM.ExecState(1, 1, 32) { vm = new VM(ts, null) };
  }

  [Benchmark(Baseline = true)]
  public void HandWrittenCs()
  {
    HandFib(N);
  }

  //what the older bench measured for the CLR backend: a typed C# call, no crossing at all
  [Benchmark]
  public void CompiledDirectCall()
  {
    gen_direct(N);
  }

  //the compatible one: a Val in, a Val out, the shape the VM speaks
  [Benchmark]
  public void CompiledThroughValSeam()
  {
    seam_exec.stack.Push(Val.NewInt(N));
    gen_seam(seam_exec, seam_args);
    seam_exec.stack.PopRelease();
  }

  //a seam whose body does nothing: whatever this costs is the crossing path's fixed price
  [Benchmark]
  public void TrivialSeam()
  {
    gen_seam_trivial(seam_exec, seam_args0);
    seam_exec.stack.PopRelease();
  }

  //what the crossing itself costs, with no call behind it
  [Benchmark]
  public void ValPushPopOnly()
  {
    seam_exec.stack.Push(Val.NewInt(N));
    seam_exec.stack.PopRelease();
  }

  //the same crossing written out here rather than generated - if this matches the seam then
  //the generated code adds nothing, and the cost is the crossing
  [Benchmark]
  public void DirectCallWithTheSameValDance()
  {
    seam_exec.stack.Push(Val.NewInt(N));
    var a = seam_exec.stack.PopRelease();
    seam_exec.stack.Push(Val.NewInt(gen_direct((long)a.num)));
    seam_exec.stack.PopRelease();
  }

  [Benchmark]
  public void VMBytecode()
  {
    bhl_vm.Execute(bhl_fib, N);
  }
}
