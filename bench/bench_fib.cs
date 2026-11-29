using System;
using System.IO;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Diagnosers;
using bhl;
using MoonSharp.Interpreter;
using NLua;

[EventPipeProfiler(EventPipeProfile.CpuSampling)]
public class BenchFibonacciAssorted : BHL_TestBase
{
  VM bhl_vm;
  FuncSymbolScript bhl_fib;

  Script lua_vm;
  DynValue lua_fib;

  Lua nlua_state;
  LuaFunction nlua_fib;

  //NOTE: what the CLR backend actually emits for the same source, plain and as a coroutine -
  //      the hand written iterator below is what it used to look like
  Func<long, long> gen_fib;
  string coro_src;
  Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro> gen_fib_coro;
  bhl.spike.clr.BhlRuntime.Ret gen_ret = new bhl.spike.clr.BhlRuntime.Ret();

  Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro> gen_fib_coro_noswitch;
  Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro> gen_fib_coro_noret;
  Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro> gen_fib_coro_nopool;
  Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro> gen_fib_coro_longval;

  static Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro> MakeCoro(string src)
  {
    var m = TestCLREmitter.CompileCs(src).GetType("BhlScript").GetMethod("fib");
    return (Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro>)
      m.CreateDelegate(typeof(Func<long, bhl.spike.clr.BhlRuntime.Ret, bhl.spike.clr.BhlRuntime.Coro>));
  }

  //FuncSymbolScript fs_imported;
  //FuncSymbolScript fs_class_imported;
  //FuncSymbolScript fs_interface_imported;

  //public BenchFibonacciImported()
  //{
  //  string fib1 = @"
  //  import ""fib2""

  //  func int fib1(int x)
  //  {
  //    if(x == 0) {
  //      return 0
  //    } else {
  //      if(x == 1) {
  //        return 1
  //      } else {
  //        return fib2(x - 1) + fib2(x - 2)
  //      }
  //    }
  //  }

  //  class Fib1
  //  {
  //    func int fib1(int x, Fib2 f2)
  //    {
  //      if(x == 0) {
  //        return 0
  //      } else {
  //        if(x == 1) {
  //          return 1
  //        } else {
  //          return f2.fib2(x - 1, this) + f2.fib2(x - 2, this)
  //        }
  //      }
  //    }
  //  }

  //  interface IFib
  //  {
  //    func int fib(int x, IFib f)
  //  }

  //  class Fib : IFib
  //  {
  //    func int fib(int x, IFib f)
  //    {
  //      if(x == 0) {
  //        return 0
  //      } else {
  //        if(x == 1) {
  //          return 1
  //        } else {
  //          return f.fib(x - 1, this) + f.fib(x - 2, this)
  //        }
  //      }
  //    }
  //  }
  //  ";

  //  string fib2 = @"
  //  import ""fib1""

  //  func int fib2(int x)
  //  {
  //    if(x == 0) {
  //      return 0
  //    } else {
  //      if(x == 1) {
  //        return 1
  //      } else {
  //        return fib1(x - 1) + fib1(x - 2)
  //      }
  //    }
  //  }

  //  class Fib2
  //  {
  //    func int fib2(int x, Fib1 f1)
  //    {
  //      if(x == 0) {
  //        return 0
  //      } else {
  //        if(x == 1) {
  //          return 1
  //        } else {
  //          return f1.fib1(x - 1, this) + f1.fib1(x - 2, this)
  //        }
  //      }
  //    }
  //   }
  //  ";

  //  string test = @"
  //  import ""fib1""
  //  import ""fib2""

  //  func int fib(int x)
  //  {
  //    if(x == 0) {
  //      return 0
  //    } else {
  //      if(x == 1) {
  //        return 1
  //      } else {
  //        return fib(x - 1) + fib(x - 2)
  //      }
  //    }
  //  }

  //  func test_simple()
  //  {
  //    int x = 15
  //    fib(x)
  //  }

  //  func test_imported()
  //  {
  //    int x = 15
  //    fib1(x)
  //  }

  //  func test_class_imported()
  //  {
  //    int x = 15
  //    var f1 = new Fib1
  //    var f2 = new Fib2
  //    f1.fib1(x, f2)
  //  }

  //  func test_interface_imported()
  //  {
  //    int x = 15
  //    IFib f = new Fib
  //    f.fib(x, f)
  //  }
  //  ";

  //  vm = MakeVM(new Dictionary<string, string>() {
  //      {"fib1.bhl", fib1},
  //      {"fib2.bhl", fib2},
  //      {"test.bhl", test},
  //    }
  //  ).GetAwaiter().GetResult();

  //  vm.LoadModule("test");
  //  fs_simple =
  //    (FuncSymbolScript)new VM.SymbolSpec("test", "test_simple").LoadFuncSymbol(vm);
  //  fs_imported =
  //    (FuncSymbolScript)new VM.SymbolSpec("test", "test_imported").LoadFuncSymbol(vm);
  //  fs_class_imported =
  //    (FuncSymbolScript)new VM.SymbolSpec("test", "test_class_imported").LoadFuncSymbol(vm);
  //  fs_interface_imported =
  //    (FuncSymbolScript)new VM.SymbolSpec("test", "test_interface_imported").LoadFuncSymbol(vm);
  //}

  public BenchFibonacciAssorted()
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
    ";

    string lua = @"
    function fib(n)
        if n == 0 then
            return 0
        else
            if n == 1 then
              return 1
            else
              return fib(n - 1) + fib(n - 2)
            end
        end
    end
    ";

    bhl_vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }
    ).GetAwaiter().GetResult();

    bhl_vm.LoadModule("test");
    bhl_vm.TryFindFuncAddr("fib", out var addr);
    bhl_fib = addr.fs;

    lua_vm = new Script();
    lua_vm.DoString(lua);
    lua_fib = lua_vm.Globals.Get("fib");

    nlua_state = new Lua();
    nlua_state.DoString(lua);
    nlua_fib = nlua_state["fib"] as LuaFunction;

    {
      var ts = new Types();
      var res = Parse(test, ts, throw_errors: true).result;
      var src = bhl.spike.clr.CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);
      var m = TestCLREmitter.CompileCs(src).GetType("BhlScript").GetMethod("fib");
      gen_fib = (Func<long, long>)m.CreateDelegate(typeof(Func<long, long>));
    }

    {
      //NOTE: a coro is called through yield, which is a different program - not the plain
      //      one with a keyword in front of it
      string coro = @"
      coro func int fib(int x)
      {
        if(x == 0) {
          return 0
        } else {
          if(x == 1) {
            return 1
          } else {
            return (yield fib(x - 1)) + (yield fib(x - 2))
          }
        }
      }
      ";

      var ts = new Types();
      var res = Parse(coro, ts, throw_errors: true).result;
      coro_src = bhl.spike.clr.CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);
      gen_fib_coro = MakeCoro(coro_src);
    }

    //NOTE: the same emitted source with one thing taken out at a time, to see which of the
    //      differences from the hand written frame above costs what
    gen_fib_coro_noswitch = MakeCoro(coro_src.Replace(
      "switch(__state)\n      {\n        case -1: return false;\n" +
      "        case 1: goto __L1;\n        case 2: goto __L2;\n      }", ""));

    gen_fib_coro_noret = MakeCoro(coro_src.Replace(
      "if(__ret != null) __ret.val = __val;", ""));

    gen_fib_coro_nopool = MakeCoro(coro_src
      .Replace("if(__pooled) return;", "")
      .Replace("__pooled = true;", ""));

    //NOTE: the exit value rides in a double on the base Coro, so an int one converts on the
    //      way in and on the way out - this is the same frame with a long channel instead
    gen_fib_coro_longval = MakeCoro(coro_src
      .Replace("public long v_x;", "public long v_x; public long __lval;")
      .Replace("__val = 0L;", "__lval = 0L;")
      .Replace("__val = 1L;", "__lval = 1L;")
      .Replace("__val = (__v5 + __v7);", "__lval = (__v5 + __v7);")
      .Replace("((long)__co4.__val)", "__co4.__lval")
      .Replace("((long)__co6.__val)", "__co6.__lval")
      .Replace("__ret.val = __val;", "__ret.val = __lval;"));

    //NOTE: every one of them answers the same thing, or the numbers below mean nothing
    if(gen_fib(15) != 610)
      throw new Exception("generated fib: " + gen_fib(15));
    {
      var r = new bhl.spike.clr.BhlRuntime.Ret();
      bhl.spike.clr.BhlRuntime.Run(gen_fib_coro(15, r), r);
      if(r.val != 610)
        throw new Exception("generated coro fib: " + r.val);
    }
    {
      var c = FibSM.Get(15);
      while(c.MoveNext()) {}
      if(c.ret != 610)
        throw new Exception("hand pooled fib: " + c.ret);
      c.Dispose();
    }
  }

  static int fib(int x)
  {
    if(x == 0) {
      return 0;
    } else {
      if(x == 1) {
        return 1;
      } else {
        return fib(x - 1) + fib(x - 2);
      }
    }
  }

  [Benchmark(Baseline = true)]
  public void FibonacciDotNet()
  {
    fib(15);
  }

  //NOTE: what a CLR backend would emit for a 'coro func int fib(int)' - an IEnumerator with
  //      a return channel, driven by the caller. See spikes/clr/
  public class Ret { public double val; }

  public struct Tick {}

  static IEnumerator<Tick> fib_coro(double x, Ret ret)
  {
    if(x == 0) { ret.val = 0; yield break; }
    if(x == 1) { ret.val = 1; yield break; }

    var r1 = new Ret();
    var co1 = fib_coro(x - 1, r1);
    try { while(co1.MoveNext()) yield return default(Tick); }
    finally { co1.Dispose(); }

    var r2 = new Ret();
    var co2 = fib_coro(x - 2, r2);
    try { while(co2.MoveNext()) yield return default(Tick); }
    finally { co2.Dispose(); }

    ret.val = r1.val + r2.val;
  }

  [Benchmark]
  public void FibonacciCoroStyleCs()
  {
    var ret = new Ret();
    var co = fib_coro(15, ret);
    while(co.MoveNext())
    {}
    co.Dispose();
  }

  [Benchmark]
  public void FibonacciGeneratedCs()
  {
    gen_fib(15);
  }

  [Benchmark]
  public void FibonacciGeneratedCoroCs()
  {
    bhl.spike.clr.BhlRuntime.Run(gen_fib_coro(15, gen_ret), gen_ret);
  }

  //NOTE: the shape the emitter emits, written by hand - so the generated row above is
  //      measured against the same thing rather than against the iterator below
  public sealed class FibSM : bhl.spike.clr.BhlRuntime.Coro
  {
    public long x;
    public long ret;
    public FibSM __next;
    FibSM a, b;
    int state;

    public static FibSM Get(long x)
    {
      var c = bhl.spike.clr.BhlRuntime.CoroPool<FibSM>.head;
      if(c == null)
        c = new FibSM();
      else
      {
        bhl.spike.clr.BhlRuntime.CoroPool<FibSM>.head = c.__next;
        c.__next = null;
      }
      c.x = x;
      c.state = 0;
      return c;
    }

    public override bool MoveNext()
    {
      if(x == 0) { ret = 0; return false; }
      if(x == 1) { ret = 1; return false; }

      a = Get(x - 1);
      while(a.MoveNext()) {}
      long va = a.ret;
      a.Dispose();
      a = null;

      b = Get(x - 2);
      while(b.MoveNext()) {}
      long vb = b.ret;
      b.Dispose();
      b = null;

      ret = va + vb;
      return false;
    }

    public override void Dispose()
    {
      __next = bhl.spike.clr.BhlRuntime.CoroPool<FibSM>.head;
      bhl.spike.clr.BhlRuntime.CoroPool<FibSM>.head = this;
    }
  }

  [Benchmark]
  public void FibonacciGenCoroNoSwitch()
  {
    bhl.spike.clr.BhlRuntime.Run(gen_fib_coro_noswitch(15, gen_ret), gen_ret);
  }

  [Benchmark]
  public void FibonacciGenCoroNoRet()
  {
    bhl.spike.clr.BhlRuntime.Run(gen_fib_coro_noret(15, gen_ret), gen_ret);
  }

  [Benchmark]
  public void FibonacciGenCoroNoPoolGuard()
  {
    bhl.spike.clr.BhlRuntime.Run(gen_fib_coro_nopool(15, gen_ret), gen_ret);
  }

  [Benchmark]
  public void FibonacciGenCoroLongVal()
  {
    bhl.spike.clr.BhlRuntime.Run(gen_fib_coro_longval(15, gen_ret), gen_ret);
  }

  //NOTE: the same frame again, but shaped exactly as the emitter shapes one - the factory
  //      is a method of its own, the temps are fields, the exit value is the base's double
  public sealed class FibSMFull : bhl.spike.clr.BhlRuntime.Coro
  {
    public long v_x;
    public FibSMFull __co4;
    public long __v5;
    public FibSMFull __co6;
    public long __v7;
    public bhl.spike.clr.BhlRuntime.Ret __ret;
    public int __state;
    public bool __pooled;
    public FibSMFull __next;

    public static FibSMFull __Get()
    {
      var c = bhl.spike.clr.BhlRuntime.CoroPool<FibSMFull>.head;
      if(c == null) return new FibSMFull();
      bhl.spike.clr.BhlRuntime.CoroPool<FibSMFull>.head = c.__next;
      c.__next = null;
      return c;
    }

    public static FibSMFull fib(long v_x, bhl.spike.clr.BhlRuntime.Ret __ret = null)
    {
      var __sm = __Get();
      __sm.__state = 0;
      __sm.__pooled = false;
      __sm.v_x = v_x;
      __sm.__ret = __ret;
      return __sm;
    }

    public override bool MoveNext()
    {
      switch(__state)
      {
        case -1: return false;
        case 1: goto __L1;
        case 2: goto __L2;
      }
      if(!((v_x == 0L))) goto __if1n;
      __val = 0L;
      goto __done;
      __if1n: ;
      if(!((v_x == 1L))) goto __if3n;
      __val = 1L;
      goto __done;
      __if3n: ;
      __co4 = fib((v_x - 1L), __ret: null);
      __L1: ;
      if(__co4.MoveNext()) { __state = 1; return true; }
      __v5 = ((long)__co4.__val);
      __co4.Dispose(); __co4 = null;
      __co6 = fib((v_x - 2L), __ret: null);
      __L2: ;
      if(__co6.MoveNext()) { __state = 2; return true; }
      __v7 = ((long)__co6.__val);
      __co6.Dispose(); __co6 = null;
      __val = (__v5 + __v7);
      __done: ;
      if(__ret != null) __ret.val = __val;
      __state = -1;
      return false;
    }

    public override void Dispose()
    {
      if(__pooled) return;
      __pooled = true;
      if(__co4 != null) { __co4.Dispose(); __co4 = null; }
      if(__co6 != null) { __co6.Dispose(); __co6 = null; }
      __next = bhl.spike.clr.BhlRuntime.CoroPool<FibSMFull>.head;
      bhl.spike.clr.BhlRuntime.CoroPool<FibSMFull>.head = this;
    }
  }

  [Benchmark]
  public void FibonacciHandPooledSMFull()
  {
    var r = new bhl.spike.clr.BhlRuntime.Ret();
    var c = FibSMFull.fib(15, r);
    while(c.MoveNext())
    {}
    c.Dispose();
  }

  [Benchmark]
  public void FibonacciHandPooledSM()
  {
    var c = FibSM.Get(15);
    while(c.MoveNext())
    {}
    c.Dispose();
  }

  [Benchmark]
  public void FibonacciBHL()
  {
    bhl_vm.Execute(bhl_fib, 15);
  }

  [Benchmark]
  public void FibonacciMoonsharp()
  {
    lua_vm.Call(lua_fib, DynValue.NewNumber(15));
  }

  [Benchmark]
  public void FibonacciNLua()
  {
    nlua_fib.Call(15);
  }
}
