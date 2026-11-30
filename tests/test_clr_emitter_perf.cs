using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using bhl;
using bhl.spike.clr;
using Xunit;
using Xunit.Abstractions;

public class TestCLREmitterPerf : BHL_TestBase
{
  readonly ITestOutputHelper _o;
  public TestCLREmitterPerf(ITestOutputHelper o) { _o = o; }

  const string FIB = @"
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

  static long HandFib(long x)
  {
    if(x == 0) return 0;
    if(x == 1) return 1;
    return HandFib(x - 1) + HandFib(x - 2);
  }

  static long Alloc(Action a)
  {
    a();
    long before = GC.GetAllocatedBytesForCurrentThread();
    a();
    return GC.GetAllocatedBytesForCurrentThread() - before;
  }

  //NOTE: by wall clock, not by a count. The JIT waits out a quiet period of about 100ms
  //      before it even starts counting calls towards tier1, so a warm up of a few dozen
  //      passes finishes while everything is still tier0 - and then the numbers are of
  //      unoptimised code, which is what they were until this was noticed
  const int WARMUP_MS = 300;

  static double Time(Action a, int iters)
  {
    var warm = Stopwatch.StartNew();
    while(warm.ElapsedMilliseconds < WARMUP_MS)
      for(int i = 0; i < iters; ++i)
        a();

    var sw = Stopwatch.StartNew();
    for(int i = 0; i < iters; ++i)
      a();
    sw.Stop();
    return sw.Elapsed.TotalMilliseconds / iters;
  }

  //NOTE: run with -v detailed to see the numbers, the asserts only guard correctness
  [Fact]
  public void Run()
  {
    const int N = 25;
    const int ITERS = 20;

    var parse_ts = new Types();
    var res = Parse(FIB, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);
    _o.WriteLine(src);

    var m = TestCLREmitter.CompileCs(src).GetType("BhlScript").GetMethod("fib");
    var gen = (Func<long, long>)m.CreateDelegate(typeof(Func<long, long>));

    var vm = MakeVM(FIB);
    vm.TryFindFuncAddr("fib", out var addr);
    var fs = addr.fs;

    Assert.Equal(75025, gen(N));
    Assert.Equal(75025, HandFib(N));

    double t_vm = Time(() => vm.Execute(fs, N), ITERS);
    double t_gen = Time(() => gen(N), ITERS);
    double t_hand = Time(() => HandFib(N), ITERS);

    _o.WriteLine($"fib({N}) x{ITERS}");
    _o.WriteLine($"  VM           {t_vm,8:F3} ms   1.00x");
    _o.WriteLine($"  generated C# {t_gen,8:F3} ms   {t_vm / t_gen,6:F1}x");
    _o.WriteLine($"  hand C#      {t_hand,8:F3} ms   {t_vm / t_hand,6:F1}x");

    RunCoro();
    RunParal();
    RunFibers();
    RunNatives();
  }

  const string NATIVES = @"
    func float test(int n) {
      float s = 0
      for(int i = 0; i < n; i++) {
        s = s + nat_add((float)i, 1)
      }
      return s
    }
    ";

  static void BindAdd(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "nat_add", ts.T("float"),
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        double b = exec.stack.PopRelease().num;
        double a = exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewFlt(a + b));
        return null;
      },
      new FuncArgSymbol("a", ts.T("float")),
      new FuncArgSymbol("b", ts.T("float"))
    ));
  }

  //NOTE: the same thing with no binding written for it at all - BhlNatives picks it up by
  //      reflection, the VM gets a stack shim and the emitter calls it outright
  public static class Unbound
  {
    public static double nat_add(double a, double b) { return a + b; }
  }

  static double DirectAdd(double a, double b) { return a + b; }

  static double HandNatives(long n)
  {
    double s = 0;
    for(long i = 0; i < n; i++)
      s = s + DirectAdd((double)i, 1);
    return s;
  }

  void RunNatives()
  {
    const int N = 20000;
    const int ITERS = 50;

    var parse_ts = new Types();
    BindAdd(parse_ts);
    var res = Parse(NATIVES, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var gen_type = TestCLREmitter.CompileCs(src);
    var t = gen_type.GetType("BhlScript");
    TestCLREmitter.BindNatives(t, parse_ts);
    var gen = (Func<long, double>)t.GetMethod("test").CreateDelegate(typeof(Func<long, double>));

    var vm = MakeVM(NATIVES, ts => BindAdd(ts));
    vm.TryFindFuncAddr("test", out var addr);
    var fs = addr.fs;

    Assert.Equal(HandNatives(N), gen(N));
    Assert.Equal(HandNatives(N), vm.Execute(fs, N).Pop().num);

    //NOTE: the same script again, with a manifest saying what the native is in C# - which is
    //      what makes the generated code call it outright instead of through the stack
    var un_ts = new Types();
    BhlNatives.Register(un_ts, typeof(Unbound));
    var un_res = Parse(NATIVES, un_ts).result;
    var un_manifest = new NativeManifest();
    un_manifest.Add("nat_add", NativeManifest.Kind.Func,
      typeof(Unbound).FullName.Replace("+", "."), "nat_add");
    var un_src = CsEmitter.Emit(un_res.ast, "BhlScript", un_res.module.ns, un_manifest);
    Assert.Contains("Unbound.nat_add(", un_src);
    var un_t = TestCLREmitter.CompileCs(un_src).GetType("BhlScript");
    TestCLREmitter.BindNatives(un_t, un_ts);
    var un_gen = (Func<long, double>)un_t.GetMethod("test").CreateDelegate(typeof(Func<long, double>));

    var un_vm = MakeVM(NATIVES, ts => BhlNatives.Register(ts, typeof(Unbound)));
    un_vm.TryFindFuncAddr("test", out var un_addr);
    var un_fs = un_addr.fs;

    Assert.Equal(HandNatives(N), un_gen(N));
    Assert.Equal(HandNatives(N), un_vm.Execute(un_fs, N).Pop().num);

    double t_vm = Time(() => vm.Execute(fs, N), ITERS);
    double t_gen = Time(() => gen(N), ITERS);
    double t_un_vm = Time(() => un_vm.Execute(un_fs, N), ITERS);
    double t_un_gen = Time(() => un_gen(N), ITERS);
    double t_hand = Time(() => HandNatives(N), ITERS);

    _o.WriteLine($"{N} native calls x{ITERS}");
    _o.WriteLine($"  VM, hand binding   {t_vm,8:F3} ms   1.00x");
    _o.WriteLine($"  VM, reflected      {t_un_vm,8:F3} ms   {t_vm / t_un_vm,6:F1}x");
    _o.WriteLine($"  gen, bridged       {t_gen,8:F3} ms   {t_vm / t_gen,6:F1}x");
    _o.WriteLine($"  gen, direct call   {t_un_gen,8:F3} ms   {t_vm / t_un_gen,6:F1}x");
    _o.WriteLine($"  hand written C#    {t_hand,8:F3} ms   {t_vm / t_hand,6:F1}x");
  }

  //NOTE: what a frame actually looks like - many independent coros, each stepped once, most
  //      of them suspended most of the time
  const string FIBERS = @"
    coro func int step(int k) {
      yield()
      return k + 1
    }

    coro func worker(int k) {
      defer { }
      int s = 0
      paral {
        {
          defer { }
          for(int i = 0; i < 3; i++) {
            s = s + (yield step(k))
          }
        }
        {
          yield()
          yield()
          yield()
          yield()
          yield()
          yield()
          yield()
          yield()
        }
      }
    }
    ";

  void RunFibers()
  {
    const int N = 500;
    const int ITERS = 20;

    var parse_ts = new Types();
    var res = Parse(FIBERS, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var m = TestCLREmitter.CompileCs(src).GetType("BhlScript").GetMethod("worker");
    var gen = (Func<long, BhlRuntime.Ret, BhlRuntime.Coro>)
      m.CreateDelegate(typeof(Func<long, BhlRuntime.Ret, BhlRuntime.Coro>));

    var vm = MakeVM(FIBERS);
    vm.TryFindFuncAddr("worker", out var addr);
    var fs = addr.fs;

    int vm_frames = 0;
    Action run_vm = () => {
      for(int i = 0; i < N; ++i)
        vm.Start(fs, new FuncArgsInfo(1), new StackList<Val>(Val.NewInt(i)));
      //NOTE: the Tick that returns false is the one the last fiber finished on, so it counts
      vm_frames = 0;
      while(true)
      {
        bool more = vm.Tick();
        ++vm_frames;
        if(!more)
          break;
      }
    };

    //NOTE: the scheduler the generated side doesn't have - step each, swap out the finished
    var live = new BhlRuntime.Coro[N];
    int gen_frames = 0;
    Action run_gen = () => {
      for(int i = 0; i < N; ++i)
        live[i] = gen(i, null);

      gen_frames = 0;
      int n = N;
      while(n > 0)
      {
        for(int i = 0; i < n; )
        {
          if(live[i].MoveNext())
            ++i;
          else
          {
            live[i].Dispose();
            live[i] = live[--n];
          }
        }
        ++gen_frames;
      }
    };

    run_vm();
    run_gen();
    Assert.Equal(vm_frames, gen_frames);

    double t_vm = Time(run_vm, ITERS);
    double t_gen = Time(run_gen, ITERS);
    long a_vm = Alloc(run_vm);
    long a_gen = Alloc(run_gen);

    _o.WriteLine($"{N} fibers x {vm_frames} frames, x{ITERS} runs");
    _o.WriteLine($"  VM           {t_vm,8:F3} ms   1.00x   {t_vm / vm_frames * 1000,7:F1} us/frame   {a_vm} bytes/run");
    _o.WriteLine($"  generated C# {t_gen,8:F3} ms   {t_vm / t_gen,6:F1}x   {t_gen / gen_frames * 1000,7:F1} us/frame   {a_gen} bytes/run");
  }

  //NOTE: paral setup and teardown rather than deep recursion - branches starting, yielding a
  //      few frames, losing and unwinding their defers, which is what gameplay scripts do
  const string PARAL = @"
    coro func int worker(int k) {
      defer { }
      int s = 0
      for(int i = 0; i < 3; i++) {
        yield()
        s = s + k
      }
      return s
    }

    coro func int job(int k) {
      int r = 0
      paral {
        {
          defer { }
          r = yield worker(k)
        }
        {
          yield()
          yield()
          yield()
          yield()
          yield()
          r = -1
        }
      }
      paral_all {
        {
          r = r + (yield worker(1))
        }
        {
          defer { }
          yield()
          yield()
        }
      }
      return r
    }

    coro func int test(int n) {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + (yield job(i))
      }
      return s
    }
    ";

  void RunParal()
  {
    const int N = 200;
    const int ITERS = 50;

    var parse_ts = new Types();
    var res = Parse(PARAL, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);
    _o.WriteLine(src);

    var m = TestCLREmitter.CompileCs(src).GetType("BhlScript").GetMethod("test");
    var gen = (Func<long, BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>)
      m.CreateDelegate(typeof(Func<long, BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>));

    var vm = MakeVM(PARAL);
    vm.TryFindFuncAddr("test", out var addr);
    var fs = addr.fs;

    var ret = new BhlRuntime.Ret();
    Action run_gen = () => BhlRuntime.Run(gen(N, ret), ret);

    //NOTE: this one really suspends, so the fiber has to be ticked rather than run in one go
    Func<double> tick_vm = () => {
      var fb = vm.Start(fs, new FuncArgsInfo(1), new StackList<Val>(Val.NewInt(N)));
      while(vm.Tick())
      {}
      return fb.Stack.sp > 0 ? fb.Stack.Pop().num : 0;
    };
    Action run_vm = () => tick_vm();

    run_gen();
    Assert.Equal(tick_vm(), ret.val);

    double t_vm = Time(run_vm, ITERS);
    double t_gen = Time(run_gen, ITERS);
    long a_vm = Alloc(run_vm);
    long a_gen = Alloc(run_gen);

    _o.WriteLine($"paral job x{N}, x{ITERS} runs");
    _o.WriteLine($"  VM           {t_vm,8:F3} ms   1.00x   {a_vm} bytes/run");
    _o.WriteLine($"  generated C# {t_gen,8:F3} ms   {t_vm / t_gen,6:F1}x   {a_gen} bytes/run");
  }

  const string FIB_CORO = @"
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

  //NOTE: what the emitter would produce without the Drive() wrapper - the try/finally inline
  static System.Collections.Generic.IEnumerator<BhlRuntime.Tick> HandCoro(long x, BhlRuntime.Ret ret)
  {
    if(x == 0) { ret.val = 0; yield break; }
    if(x == 1) { ret.val = 1; yield break; }

    var r1 = new BhlRuntime.Ret();
    var co1 = HandCoro(x - 1, r1);
    try { while(co1.MoveNext()) yield return default(BhlRuntime.Tick); }
    finally { co1.Dispose(); }

    var r2 = new BhlRuntime.Ret();
    var co2 = HandCoro(x - 2, r2);
    try { while(co2.MoveNext()) yield return default(BhlRuntime.Tick); }
    finally { co2.Dispose(); }

    ret.val = r1.val + r2.val;
  }

  //NOTE: what the emitter could emit instead of 'yield' - an explicit state machine class,
  //      pooled, carrying its own return value. Resumable like an iterator, but rentable.
  class FibCoro
  {
    [ThreadStatic]
    static System.Collections.Generic.Stack<FibCoro> _pool;

    int _state;
    long _x;
    double _r1;
    FibCoro _child;
    public double ret;

    public static FibCoro Get(long x)
    {
      var p = _pool ?? (_pool = new System.Collections.Generic.Stack<FibCoro>());
      var c = p.Count > 0 ? p.Pop() : new FibCoro();
      c._state = 0; c._x = x; c._r1 = 0; c._child = null; c.ret = 0;
      return c;
    }

    public void Dispose()
    {
      if(_child != null) { _child.Dispose(); _child = null; }
      (_pool ?? (_pool = new System.Collections.Generic.Stack<FibCoro>())).Push(this);
    }

    public bool MoveNext()
    {
      switch(_state)
      {
        case 0:
          if(_x == 0) { ret = 0; return false; }
          if(_x == 1) { ret = 1; return false; }
          _child = Get(_x - 1);
          _state = 1;
          goto case 1;
        case 1:
          if(_child.MoveNext()) return true;
          _r1 = _child.ret;
          _child.Dispose(); _child = null;
          _child = Get(_x - 2);
          _state = 2;
          goto case 2;
        case 2:
          if(_child.MoveNext()) return true;
          ret = _r1 + _child.ret;
          _child.Dispose(); _child = null;
          return false;
      }
      return false;
    }
  }

  static double RunFibCoro(long n)
  {
    var c = FibCoro.Get(n);
    while(c.MoveNext())
    {}
    double v = c.ret;
    c.Dispose();
    return v;
  }

  void RunCoro()
  {
    const int N = 20;
    const int ITERS = 200;

    var parse_ts = new Types();
    var res = Parse(FIB_CORO, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);
    _o.WriteLine(src);

    var m = TestCLREmitter.CompileCs(src).GetType("BhlScript").GetMethod("fib");
    //NOTE: a delegate, not MethodInfo.Invoke - reflection per iteration was being counted
    //      against the generated code
    var gen_fib = (Func<long, BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>)
      m.CreateDelegate(typeof(Func<long, BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>));

    var vm = MakeVM(FIB_CORO);
    vm.TryFindFuncAddr("fib", out var addr);
    var fs = addr.fs;

    {
      var r0 = new BhlRuntime.Ret();
      var c0 = gen_fib(N, r0);
      BhlRuntime.Run(c0, r0);
      Assert.Equal(6765, r0.val);
      Assert.Equal(6765, vm.Execute(fs, N).Pop().num);
    }

    double t_vm = Time(() => vm.Execute(fs, N), ITERS);
    double t_gen = Time(() => {
      var ret = new BhlRuntime.Ret();
      BhlRuntime.Run(gen_fib(N, ret), ret);
    }, ITERS);

    _o.WriteLine($"coro fib({N}) x{ITERS}");
    _o.WriteLine($"  VM           {t_vm,8:F3} ms   1.00x");
    double t_hand = Time(() => {
      var ret = new BhlRuntime.Ret();
      var co = HandCoro(N, ret);
      BhlRuntime.Run(co, ret);
    }, ITERS);

    _o.WriteLine($"  generated C# {t_gen,8:F3} ms   {t_vm / t_gen,6:F1}x");
    _o.WriteLine($"  hand C# coro {t_hand,8:F3} ms   {t_vm / t_hand,6:F1}x");

    Assert.Equal(6765, RunFibCoro(N));
    double t_sm = Time(() => RunFibCoro(N), ITERS);
    _o.WriteLine($"  pooled SM    {t_sm,8:F3} ms   {t_vm / t_sm,6:F1}x");

    //NOTE: 2*fib(N+1)-1 = 21891 fib calls for N=20
    long a_vm = Alloc(() => vm.Execute(fs, N));
    const int CALLS = 21891;

    var gen_co = (Func<long, BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>)
      m.CreateDelegate(typeof(Func<long, BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>));

    long a_gen = Alloc(() => {
      var ret = new BhlRuntime.Ret();
      BhlRuntime.Run(gen_co(N, ret), ret);
    });
    long a_hand = Alloc(() => {
      var ret = new BhlRuntime.Ret();
      BhlRuntime.Run(HandCoro(N, ret), ret);
    });
    _o.WriteLine($"  bytes/run    VM {a_vm}   generated {a_gen} ({a_gen / (double)CALLS:F0}/call)   hand {a_hand} ({a_hand / (double)CALLS:F0}/call)");

    long a_ret = Alloc(() => { var r = new BhlRuntime.Ret(); GC.KeepAlive(r); });
    long a_iter = Alloc(() => { var c = HandCoro(0, null); GC.KeepAlive(c); });
    long a_sm = Alloc(() => RunFibCoro(N));
    _o.WriteLine($"  bytes/run    pooled SM {a_sm}");

    long a_gen_iter = Alloc(() => { var c = gen_co(0, null); GC.KeepAlive(c); });
    _o.WriteLine($"  Ret {a_ret}   hand iterator {a_iter}   generated iterator {a_gen_iter}");
  }
}
