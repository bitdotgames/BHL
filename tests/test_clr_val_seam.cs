using System;
using System.Reflection;
using bhl;
using bhl.spike.clr;
using Xunit;

//The seam that makes the two backends interchangeable: a compiled func keeps its plain C#
//signature for compiled callers, and gains a Val stack entry point the VM can call - the same
//shape a native binding has. A compiled module can then register itself as one
public class TestCLRValSeam : BHL_TestBase
{
  Types _ts;

  MethodInfo Seam(string bhl, string fn, Action<Types> ts_fn = null)
  {
    _ts = new Types();
    ts_fn?.Invoke(_ts);
    var res = Parse(bhl, _ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, vm_seam: true);
    var t = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    //NOTE: an array or an object seam names a runtime type ref, resolved here
    TestCLREmitter.BindNatives(t, _ts, res.module.ns);
    return t.GetMethod("__vm_" + fn, BindingFlags.Public | BindingFlags.Static);
  }

  //drives a seam the way the VM's CallNative does: args pushed left to right, anything the
  //func returns left on the stack. A Val is a struct, so what's left is told by the stack
  //pointer rather than by a null
  static VM.ExecState CallThroughSeam(MethodInfo seam, params Val[] args)
  {
    var vm = new VM(new Types(), null);
    var exec = new VM.ExecState(1, 1, 16) { vm = vm };
    for(int i = 0; i < args.Length; ++i)
      exec.stack.Push(args[i]);

    //a plain func is not a coroutine, so the seam hands nothing back to drive
    Assert.Null(seam.Invoke(null, new object[] { exec, new FuncArgsInfo(args.Length) }));

    return exec;
  }

  [Fact]
  public void DumpFibSeam()
  {
    string bhl = @"
    func int fib(int x) {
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
    var ts = new Types();
    var res = Parse(bhl, ts, throw_errors: true).result;
    System.Console.WriteLine(CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, vm_seam: true));
  }

  [Fact]
  public void TestScalarsCrossTheSeam()
  {
    string bhl = @"
    func int add(int a, int b) {
      return a + b
    }
    ";

    var seam = Seam(bhl, "add");
    Assert.NotNull(seam);

    var exec = CallThroughSeam(seam, Val.NewInt(40), Val.NewInt(2));
    Assert.Equal(1, exec.stack.sp);
    Assert.Equal(42, exec.stack.Pop().num);
  }

  //the order matters: the VM pushes left to right, so a seam popping naively would swap them
  [Fact]
  public void TestArgumentOrderIsPreserved()
  {
    string bhl = @"
    func int sub(int a, int b) {
      return a - b
    }
    ";

    var exec = CallThroughSeam(Seam(bhl, "sub"), Val.NewInt(10), Val.NewInt(3));
    Assert.Equal(7, exec.stack.Pop().num);
  }

  [Fact]
  public void TestStringAndBoolCross()
  {
    string bhl = @"
    func string pick(bool c, string a, string b) {
      if(c) {
        return a
      }
      return b
    }
    ";

    var exec = CallThroughSeam(Seam(bhl, "pick"),
      Val.NewBool(false), Val.NewStr("yes"), Val.NewStr("no"));
    Assert.Equal("no", exec.stack.Pop().str);
  }

  [Fact]
  public void TestFloatCrosses()
  {
    string bhl = @"
    func float half(float v) {
      return v / 2
    }
    ";

    var exec = CallThroughSeam(Seam(bhl, "half"), Val.NewFlt(5));
    Assert.Equal(2.5, exec.stack.Pop().num);
  }

  [Fact]
  public void TestVoidLeavesNothingBehind()
  {
    string bhl = @"
    func nothing(int v) {
    }
    ";

    //nothing returned means nothing left behind: the arg is consumed and the stack is as
    //it was before the call
    Assert.Equal(0, CallThroughSeam(Seam(bhl, "nothing"), Val.NewInt(1)).stack.sp);
  }

  //a signature that can't cross yet keeps its plain entry point and gains no seam, rather
  //than getting one which marshals something wrongly
  [Fact]
  public void TestAnArrayCrossesTheSeam()
  {
    string bhl = @"
    func []int twice([]int src) {
      []int res = []
      foreach(var v in src) {
        res.Add(v * 2)
      }
      return res
    }
    ";

    var seam = Seam(bhl, "twice");
    Assert.NotNull(seam);

    var vm = new VM(_ts, null);
    var exec = new VM.ExecState(1, 1, 16) { vm = vm };

    var arr = new Val();
    var arr_type = (ArrayTypeSymbol)_ts.T("[]int").Get();
    arr_type.ArrCreate(vm, ref arr);
    foreach(var n in new long[] { 1, 2, 3 })
    {
      var iv = Val.NewInt(n);
      arr_type.ArrAdd(arr, iv);
      iv._refc?.Release();
    }
    exec.stack.Push(arr);

    Assert.Null(seam.Invoke(null, new object[] { exec, new FuncArgsInfo(1) }));

    var res = exec.stack.Pop();
    Assert.Equal(3, arr_type.ArrCount(res));
    Assert.Equal(2, arr_type.ArrGetAt(res, 0).num);
    Assert.Equal(6, arr_type.ArrGetAt(res, 2).num);
  }

  //drives a coro seam the way ExecuteCoroutine does: status optimistic, tick, RUNNING means
  //come back next frame
  static int DriveToEnd(Coroutine coro, VM.ExecState exec, int limit = 20)
  {
    int ticks = 0;
    while(true)
    {
      exec.status = BHS.SUCCESS;
      coro.Tick(exec);
      ++ticks;
      if(exec.status != BHS.RUNNING)
        return ticks;
      Assert.True(ticks < limit, "coro never finished");
    }
  }

  [Fact]
  public void TestACoroCrossesAndYieldsPerTick()
  {
    string bhl = @"
    coro func int count(int n) {
      int acc = 0
      while(acc < n) {
        acc = acc + 1
        yield()
      }
      return acc
    }
    ";

    var seam = Seam(bhl, "count");
    Assert.NotNull(seam);

    var vm = new VM(_ts, null);
    var exec = new VM.ExecState(1, 1, 16) { vm = vm };
    exec.stack.Push(Val.NewInt(3));

    //a coro seam hands back something to drive rather than finishing outright
    var coro = seam.Invoke(null, new object[] { exec, new FuncArgsInfo(1) }) as Coroutine;
    Assert.NotNull(coro);

    int ticks = DriveToEnd(coro, exec);
    //one tick per yield, plus the one that runs to the end
    Assert.Equal(4, ticks);
    Assert.Equal(3, exec.stack.Pop().num);

    coro.Destruct(exec);
  }

  [Fact]
  public void TestACoroReturningNothingLeavesNothing()
  {
    string bhl = @"
    coro func spin(int n) {
      int acc = 0
      while(acc < n) {
        acc = acc + 1
        yield()
      }
    }
    ";

    var seam = Seam(bhl, "spin");
    Assert.NotNull(seam);

    var vm = new VM(_ts, null);
    var exec = new VM.ExecState(1, 1, 16) { vm = vm };
    exec.stack.Push(Val.NewInt(2));

    var coro = seam.Invoke(null, new object[] { exec, new FuncArgsInfo(1) }) as Coroutine;
    DriveToEnd(coro, exec);
    Assert.Equal(0, exec.stack.sp);

    coro.Destruct(exec);
  }

  public class Marker
  {
    public long n;
  }

  static void BindMarker(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Marker",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Marker(), type); },
      typeof(Marker)
    );
    cl.Setup();
    ts.ns.Define(cl);
  }

  //a native class is the same C# type on both sides, so the Val carries the very instance -
  //no copy, and identity survives the crossing
  [Fact]
  public void TestANativeObjectCrossesByReference()
  {
    string bhl = @"
    func Marker pass(Marker m) {
      return m
    }
    ";

    var seam = Seam(bhl, "pass", BindMarker);
    Assert.NotNull(seam);

    var vm = new VM(_ts, null);
    var exec = new VM.ExecState(1, 1, 16) { vm = vm };

    var sent = new Marker() { n = 7 };
    exec.stack.Push(Val.NewObj(sent, _ts.T("Marker").Get()));

    Assert.Null(seam.Invoke(null, new object[] { exec, new FuncArgsInfo(1) }));

    var got = exec.stack.Pop();
    Assert.Same(sent, got.obj);
    Assert.Equal(7, ((Marker)got.obj).n);
  }

  //NOTE: a seam is for global funcs - the way a host or the VM reaches into a module. A
  //      method is reached through its object, which is a different piece
  [Fact]
  public void TestAMethodGetsNoSeam()
  {
    string bhl = @"
    class Foo {
      func int twice(int v) {
        return v * 2
      }
    }
    ";

    Assert.Null(Seam(bhl, "twice"));
  }

  //a script class is still out: the body holds a generated C# class while the VM wants its
  //own ValList, which is a module registering itself rather than a crossing
  [Fact]
  public void TestAScriptClassStillGetsNoSeam()
  {
    string bhl = @"
    class Foo {
      int n
    }

    func Foo make() {
      return new Foo
    }
    ";

    Assert.Null(Seam(bhl, "make"));
  }
}
