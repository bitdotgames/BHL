using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using bhl;
using System.Text;
using bhl.spike.clr;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

// Runs a script on the VM and on generated C#, and compares. The emitter is a slice - scalar
// functions, control flow and calls - so this is a conformance harness for that slice, not a
// backend. See spikes/clr/emitter/CsEmitter.cs.
public class TestCLREmitter : BHL_TestBase
{
  //NOTE: not emitted at all when the generated code has nothing to resolve
  public static void BindNatives(Type gen, Types ts, Namespace ns = null)
  {
    gen.GetMethod("__BindNatives")?.Invoke(null, new object[] { ts, ns });
  }

  //NOTE: read once - the same set every time, and re-reading it per compile is what makes
  //      a whole suite run through the emitter fall over
  static List<MetadataReference> _refs;

  static List<MetadataReference> Refs()
  {
    if(_refs == null)
      _refs = AppDomain.CurrentDomain.GetAssemblies()
        .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
        .Select(a => MetadataReference.CreateFromFile(a.Location))
        .Cast<MetadataReference>()
        .ToList();
    return _refs;
  }

  public static Assembly CompileCs(string src)
  {
    var tree = CSharpSyntaxTree.ParseText(src);

    var refs = Refs();

    var comp = CSharpCompilation.Create(
      "clr_spike_" + Guid.NewGuid().ToString("N"),
      new[] { tree },
      refs,
      //NOTE: Release, because the default is Debug - every measurement of generated code
      //      was of code the JIT had been told not to optimise
      new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Release));

    using(var ms = new MemoryStream())
    {
      var res = comp.Emit(ms);
      if(!res.Success)
      {
        var errs = string.Join("\n", res.Diagnostics
          .Where(d => d.Severity == DiagnosticSeverity.Error)
          .Select(d => d.ToString()));
        throw new Exception("generated C# does not compile:\n" + errs + "\n--- source ---\n" + src);
      }
      return Assembly.Load(ms.ToArray());
    }
  }

  //NOTE: runs 'func_name' on the VM and on the generated C#, returns both results
  (double vm, double cs, string src) RunBoth(string bhl, string func_name, params double[] args)
  {
    //NOTE: the AST isn't kept on the compiled module, so parse separately for the emitter
    var parse_ts = new Types();
    //NOTE: a module's own symbols live on its namespace, not the Types' one
    var res = Parse(bhl, parse_ts).result;
    var ast = res.ast;
    var ns = res.module.ns;

    var cm = Compile(bhl);
    var vm = MakeVM(cm);
    var fb = args.Length == 0
      ? Execute(vm, func_name)
      : Execute(vm, func_name, args.Select(a => Val.NewFlt(a)).ToArray());
    double vm_res = fb.Stack.sp > 0 ? fb.Stack.Pop().num : 0;
    CommonChecks(vm);

    var src = CsEmitter.Emit(ast, "BhlScript", ns);
    var asm = CompileCs(src);
    var gen_type = asm.GetType("BhlScript");
    BindNatives(gen_type, parse_ts);
    var m = gen_type.GetMethod(func_name);

    var boxed = new object[args.Length];
    var ps = m.GetParameters();
    for(int i = 0; i < args.Length; ++i)
      boxed[i] = Convert.ChangeType(args[i], ps[i].ParameterType);

    double cs_res = Convert.ToDouble(m.Invoke(null, boxed) ?? 0.0);

    return (vm_res, cs_res, src);
  }

  //NOTE: imports only resolve when the modules are parsed together, the way
  //      CompilationExecutor does it - and only off real files, ParseImport stats them
  List<(AST_Module, Namespace)> ParseModules(List<string> files, Types ts)
  {
    var imports = new FileImports();
    foreach(var f in files)
      imports.Add(Path.GetFileNameWithoutExtension(f), f);

    var hub = CompileErrorsHub.MakeEmpty();
    var procs = new Dictionary<string, ANTLR_Processor>();
    foreach(var f in files)
    {
      var mdl = new bhl.ModuleDeclared(Path.GetFileNameWithoutExtension(f), f);
      procs.Add(f, ANTLR_Processor.ParseAndMakeProcessor(
        mdl, imports, File.OpenRead(f), ts, hub, null, out _));
    }

    var bundle = new ProjectCompilationStateBundle(ts);
    bundle.file2proc = procs;
    bundle.file2cached = null;
    ANTLR_Processor.ProcessAll(bundle);

    var res = new List<(AST_Module, Namespace)>();
    foreach(var f in files)
    {
      var r = procs[f].result;
      if(r.errors.Count > 0)
        throw new CompileErrorsException(r.errors);
      res.Add((r.ast, r.module.ns));
    }
    return res;
  }

  async Task AssertSameModules(Dictionary<string, string> file2src, string main_module,
    string func_name, params double[] args)
  {
    var files = MakeFiles(file2src);

    var vm = await MakeVM(files);
    vm.LoadModule(main_module);
    var fb = args.Length == 0
      ? Execute(vm, func_name)
      : Execute(vm, func_name, args.Select(a => Val.NewFlt(a)).ToArray());
    double vm_res = fb.Stack.sp > 0 ? fb.Stack.Pop().num : 0;
    CommonChecks(vm);

    var mod_ts = new Types();
    var src = CsEmitter.Emit(ParseModules(files, mod_ts), "BhlScript");
    var asm = CompileCs(src);
    var gen_type = asm.GetType("BhlScript");
    BindNatives(gen_type, mod_ts);
    var m = gen_type.GetMethod(func_name);

    var boxed = new object[args.Length];
    var ps = m.GetParameters();
    for(int i = 0; i < args.Length; ++i)
      boxed[i] = Convert.ChangeType(args[i], ps[i].ParameterType);

    double cs_res = Convert.ToDouble(m.Invoke(null, boxed) ?? 0.0);

    Assert.True(vm_res == cs_res,
      $"VM gave {vm_res}, generated C# gave {cs_res}\n--- generated ---\n{src}");
  }

  [Fact]
  public async Task TestImports()
  {
    await AssertSameModules(new Dictionary<string, string>()
      {
        {"clr_main.bhl", @"
         import ""clr_lib""

         func int test(int k) {
           Point p = new Point
           p.x = k
           return twice(p.x) + shift()
         }
        "},
        {"clr_lib.bhl", @"
         class Point { int x }

         func int shift() { return 5 }

         func int twice(int v) { return v * 2 }
        "},
      }, "clr_main", "test", 4);
  }

  [Fact]
  public void TestJsonInit()
  {
    AssertSame(@"
    class Inner { int v }
    class Outer { int a  Inner i  []int xs }

    func int test(int k) {
      Outer o = { a : k, i : { v : 3 }, xs : [1, 2] }
      return o.a*100 + o.i.v*10 + o.xs[1]
    }
    ", "test", 7);
  }

  [Fact]
  public void TestGlobalVars()
  {
    AssertSame(@"
    int g = 10

    func bump(int by) {
      g = g + by
    }

    func int test(int k) {
      bump(k)
      bump(k)
      return g
    }
    ", "test", 3);
  }

  [Fact]
  public void TestCoroLoopWithBreakAndContinue()
  {
    AssertSameTrace(@"
    coro func int count(int n) {
      int s = 0
      for(int i = 0; i < n; i++) {
        if(i == 2) {
          continue
        }
        if(i == 5) {
          break
        }
        yield()
        s = s + i
        trace((string)i + "";"")
      }
      return s
    }

    coro func test() {
      int r = yield count(8)
      trace(""="" + (string)r)
    }
    ", "test");
  }

  [Fact]
  public void TestCoroCancelledMidYieldStillRunsDefers()
  {
    AssertSameTrace(@"
    coro func slow() {
      defer { trace(""~slow;"") }
      yield()
      yield()
      yield()
      trace(""never;"")
    }

    coro func quick() {
      yield()
      trace(""quick;"")
    }

    coro func test() {
      paral {
        yield slow()
        yield quick()
      }
      trace(""done;"")
    }
    ", "test");
  }

  //NOTE: the point of the state machine lowering - a coro call rents its frame instead of
  //      allocating one, so a warm steady state allocates nothing at all
  [Theory]
  [InlineData(@"
    coro func int inner(int x) {
      yield()
      return x * 2
    }

    coro func int test() {
      int s = 0
      for(int i = 0; i < 8; i++) {
        s = s + (yield inner(i))
      }
      return s
    }
    ", 56)]
  [InlineData(@"
    coro func int slow(int x) {
      defer { }
      yield()
      yield()
      return x
    }

    coro func int test() {
      int s = 0
      for(int i = 0; i < 4; i++) {
        defer { }
        paral {
          yield slow(i)
          {
            defer { }
            yield()
            yield()
            yield()
          }
        }
        paral_all {
          {
            yield()
          }
          {
            yield()
            yield()
          }
        }
        s = s + i
      }
      return s
    }
    ", 6)]
  public void TestCoroSteadyStateAllocatesNothing(string bhl, int expected)
  {

    var parse_ts = new Types();
    var res = Parse(bhl, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);
    var gen_type = CompileCs(src).GetType("BhlScript");
    BindNatives(gen_type, parse_ts);
    var m = gen_type.GetMethod("test");

    //NOTE: a delegate and one Ret up front, so nothing the harness does lands in the count
    var make = (Func<BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>)
      m.CreateDelegate(typeof(Func<BhlRuntime.Ret, System.Collections.Generic.IEnumerator<BhlRuntime.Tick>>));
    var ret = new BhlRuntime.Ret();
    Action run = () => BhlRuntime.Run(make(ret), ret);

    //NOTE: the VM result is the contract, the allocation count is the point
    var vm = MakeVM(bhl);
    Assert.Equal(expected, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    run();
    run();

    long before = GC.GetAllocatedBytesForCurrentThread();
    run();
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.True(allocated == 0, "steady state allocated " + allocated + " bytes\n" + src);
  }

  [Fact]
  public void TestCoroDeferOnEveryExitPath()
  {
    AssertSameTrace(@"
    coro func int pick(int n) {
      defer { trace(""~fn;"") }

      for(int i = 0; i < 5; i++) {
        defer { trace(""~it"" + (string)i + "";"") }
        yield()
        if(i == n) {
          return i
        }
        if(i == 3) {
          break
        }
      }
      return -1
    }

    coro func test() {
      trace(""a="" + (string)(yield pick(2)) + "";"")
      trace(""b="" + (string)(yield pick(9)) + "";"")
    }
    ", "test");
  }

  [Fact]
  public void TestCoroNestedDefersUnwindInnerFirst()
  {
    AssertSameTrace(@"
    coro func inner() {
      defer { trace(""~inner;"") }
      yield()
      trace(""inner;"")
    }

    coro func test() {
      defer { trace(""~outer;"") }
      yield inner()
      trace(""after;"")
    }
    ", "test");
  }

  [Fact]
  public void TestReturnFromParalBranchLeavesTheFunc()
  {
    AssertSameTrace(@"
    coro func int test() {
      defer { trace(""~fn;"") }
      paral {
        {
          defer { trace(""~b0;"") }
          yield()
          return 7
        }
        {
          defer { trace(""~b1;"") }
          yield()
          yield()
          yield()
          trace(""b1done;"")
        }
      }
      trace(""after;"")
      return 1
    }
    ", "test");
  }

  [Fact]
  public void TestReturnFromParalAllBranchLeavesTheFunc()
  {
    AssertSameTrace(@"
    coro func int test() {
      paral_all {
        {
          yield()
          return 7
        }
        {
          yield()
          yield()
          trace(""b1done;"")
        }
      }
      trace(""after;"")
      return 1
    }
    ", "test");
  }

  [Fact]
  public void TestReturnUnwindsThroughNestedParals()
  {
    AssertSameTrace(@"
    coro func int test() {
      paral {
        {
          paral {
            {
              yield()
              return 5
            }
            {
              defer { trace(""~inner;"") }
              yield()
              yield()
            }
          }
          trace(""inner_after;"")
        }
        {
          defer { trace(""~outer;"") }
          yield()
          yield()
          yield()
        }
      }
      trace(""after;"")
      return 1
    }
    ", "test");
  }

  [Fact]
  public void TestCoroMethod()
  {
    AssertSameTrace(@"
    class Foo {
      int n

      coro func int twice(int k) {
        defer { trace(""~twice;"") }
        yield()
        this.n = this.n + 1
        return k * 2 + this.n
      }
    }

    coro func test() {
      Foo f = new Foo
      f.n = 1
      trace(""a="" + (string)(yield f.twice(3)) + "";"")
      trace(""b="" + (string)(yield f.twice(3)) + "";"")
    }
    ", "test");
  }

  [Fact]
  public void TestVirtualCoroMethod()
  {
    AssertSameTrace(@"
    class Base {
      coro virtual func int get() {
        yield()
        return 1
      }
    }

    class Derived : Base {
      coro override func int get() {
        yield()
        yield()
        return 2
      }
    }

    coro func int run(Base b) {
      return yield b.get()
    }

    coro func test() {
      Base a = new Base
      Base d = new Derived
      trace((string)(yield run(a)) + "";"")
      trace((string)(yield run(d)) + "";"")
    }
    ", "test");
  }

  //NOTE: a string doesn't fit in the Coro's double, and a caller holding only a Coro - a
  //      virtual method or a func pointer - still has to read it
  //NOTE: a do-while that suspends is flattened, and its continue lands where the loop's own
  //      marker already is
  [Fact]
  public void TestCoroDoWhileWithContinue()
  {
    AssertSameTrace(@"
    coro func int test() {
      int i = 0
      int s = 0
      do {
        i = i + 1
        if(i == 2) {
          continue
        }
        yield()
        s = s + i
      } while(i < 4)
      return s
    }
    ", "test");
  }

  //NOTE: BHL's own string builtins are named for BHL, not for C# - Count is Length and At is
  //      the indexer, which hands back a char where BHL wants a string
  [Fact]
  public void TestStringBuiltins()
  {
    AssertSameTrace(@"
    coro func test() {
      string s = ""hello""
      int i = 1
      trace(s.At(i) + "":"" + (string)s.Count + "":"" + (string)s.IndexOf(""ll""))
    }
    ", "test");
  }

  [Fact]
  public void TestCoroReturningWhatTheValCannotCarry()
  {
    AssertSameTrace(@"
    class Base {
      coro virtual func string get() {
        yield()
        return ""b""
      }
    }

    class Derived : Base {
      coro override func string get() {
        yield()
        yield()
        return ""d""
      }
    }

    coro func string run(Base b) {
      return yield b.get()
    }

    coro func string direct() {
      yield()
      return ""p""
    }

    coro func test() {
      Base a = new Base
      Base d = new Derived
      trace((yield run(a)) + "";"")
      trace((yield run(d)) + "";"")

      //NOTE: through a pointer, where the generated method's own Ret is not in the delegate
      coro func string() fp = direct
      trace((yield fp()) + "";"")
    }
    ", "test");
  }

  [Fact]
  public void TestCoroMethodThroughInterface()
  {
    AssertSameTrace(@"
    interface ITicker {
      coro func int tick(int k)
    }

    class Ticker : ITicker {
      coro func int tick(int k) {
        paral {
          {
            defer { trace(""~br;"") }
            yield()
            yield()
          }
          {
            yield()
            return k * 10
          }
        }
        return -1
      }
    }

    coro func test() {
      ITicker t = new Ticker
      trace((string)(yield t.tick(4)) + "";"")
    }
    ", "test");
  }

  //NOTE: stronger than comparing the final trace - a lowering that did the right things in
  //      the wrong frames would pass that and fail this, and for gameplay the frame is the
  //      unit that matters
  void AssertSameTicks(string bhl)
  {
    var cs_log = new StringBuilder();
    //NOTE: the generated code calls this very binding, so it gets the Types the AST was
    //      built against rather than a shadow copy
    var parse_ts = new Types();
    BindTrace(parse_ts, cs_log);
    var res = Parse(bhl, parse_ts).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var vm_log = new StringBuilder();
    var vm = MakeVM(bhl, ts => BindTrace(ts, vm_log));
    vm.TryFindFuncAddr("test", out var addr);
    vm.Start(addr.fs, new FuncArgsInfo(0), new StackList<Val>());

    var vm_ticks = new List<string>();
    while(vm.Tick())
      vm_ticks.Add(vm_log.ToString());
    vm_ticks.Add(vm_log.ToString());

    var gen = CompileCs(src).GetType("BhlScript");
    BindNatives(gen, parse_ts);

    var co = (BhlRuntime.Coro)gen.GetMethod("test").Invoke(null, new object[] { null });
    var cs_ticks = new List<string>();
    while(co.MoveNext())
      cs_ticks.Add(cs_log.ToString());
    cs_ticks.Add(cs_log.ToString());
    co.Dispose();

    Assert.True(string.Join(" / ", vm_ticks) == string.Join(" / ", cs_ticks),
      "per tick:\n  VM  " + string.Join("\n  VM  ", vm_ticks) +
      "\n  C#  " + string.Join("\n  C#  ", cs_ticks) + "\n--- generated ---\n" + src);
  }

  [Fact]
  public void TestTickByTickYields()
  {
    AssertSameTicks(@"
    coro func test() {
      trace(""a;"")
      yield()
      trace(""b;"")
      yield()
      trace(""c;"")
    }
    ");
  }

  [Fact]
  public void TestTickByTickCoroCall()
  {
    AssertSameTicks(@"
    coro func step(int n) {
      trace(""s"" + (string)n + ""0;"")
      yield()
      trace(""s"" + (string)n + ""1;"")
    }

    coro func test() {
      trace(""a;"")
      yield step(1)
      trace(""b;"")
      yield step(2)
      trace(""c;"")
    }
    ");
  }

  [Fact]
  public void TestTickByTickParal()
  {
    AssertSameTicks(@"
    coro func test() {
      paral {
        {
          defer { trace(""~A;"") }
          trace(""A0;"")
          yield()
          yield()
          trace(""A1;"")
        }
        {
          defer { trace(""~B;"") }
          trace(""B0;"")
          yield()
          yield()
          yield()
          trace(""B1;"")
        }
      }
      trace(""after;"")
    }
    ");
  }

  [Fact]
  public void TestTickByTickParalAllWithCoroCalls()
  {
    AssertSameTicks(@"
    coro func step(string n) {
      trace(n + ""0;"")
      yield()
      trace(n + ""1;"")
    }

    coro func test() {
      paral_all {
        {
          yield step(""A"")
          yield step(""B"")
        }
        {
          yield step(""C"")
        }
      }
      trace(""after;"")
    }
    ");
  }

  //NOTE: an omitted argument is never pushed, so the emitter must not pop one per declared
  //      parameter - found by running this over a real project
  [Fact]
  public void TestDefaultArgs()
  {
    AssertSame(@"
    func int add(int a, int b = 10, int c = 100) {
      return a + b + c
    }

    func int test(int k) {
      return add(k) * 1000000 + add(k, 2) * 1000 + add(k, 2, 3)
    }
    ", "test", 1);
  }

  //NOTE: skipping a middle one, which C# can only spell with a named argument
  [Fact]
  public void TestDefaultArgsSkippingAMiddleOne()
  {
    AssertSame(@"
    func int pick(int a, int b = 10, int c = 100) {
      return a * 10000 + b * 100 + c
    }

    func int test(int k) {
      return pick(k, c: 7)
    }
    ", "test", 3);
  }

  [Fact]
  public void TestDefaultArgsInACoro()
  {
    AssertSameTrace(@"
    coro func int step(int a, int b = 5) {
      yield()
      trace((string)(a + b) + "";"")
      return a + b
    }

    coro func test() {
      trace((string)(yield step(1)) + "";"")
      trace((string)(yield step(1, 2)) + "";"")
    }
    ", "test");
  }

  //NOTE: a coro lambda is a frame of its own, reaching the enclosing locals through __p -
  //      drm's dominant shape, 'TutorialM3(ui, script: coro func() { ... })'
  [Fact]
  public void TestCoroLambda()
  {
    AssertSameTrace(@"
    coro func run(coro func() fn) {
      trace(""pre;"")
      yield fn()
      trace(""post;"")
    }

    coro func test() {
      int n = 2
      yield run(coro func() {
        trace(""a"" + (string)n + "";"")
        yield()
        n = n + 1
        trace(""b"" + (string)n + "";"")
      })
      trace(""n="" + (string)n + "";"")
    }
    ", "test");
  }

  [Fact]
  public void TestCoroLambdaWithArgsAndResult()
  {
    AssertSameTrace(@"
    coro func int apply(coro func int(int) fn, int v) {
      return (yield fn(v)) * 10
    }

    coro func test() {
      int bias = 5
      int r = yield apply(coro func int(int x) {
        yield()
        return x + bias
      }, 2)
      trace((string)r + "";"")
    }
    ", "test");
  }

  [Fact]
  public void TestCoroLambdaWithDeferAndParal()
  {
    AssertSameTrace(@"
    coro func run(coro func() fn) {
      yield fn()
    }

    coro func test() {
      yield run(coro func() {
        defer { trace(""~lmb;"") }
        paral {
          {
            yield()
            yield()
            trace(""slow;"")
          }
          {
            yield()
            trace(""fast;"")
          }
        }
      })
      trace(""done;"")
    }
    ", "test");
  }

  //NOTE: an explicit capture list is a copy, so the lambda needs no enclosing frame and can
  //      be made in a plain func - drm's 'start(coro func() [prefab, delay] {..})'
  [Fact]
  public void TestCoroLambdaCapturingByCopyInAPlainFunc()
  {
    AssertSameTrace(@"
    coro func run(coro func() fn) {
      yield fn()
    }

    func coro func() make(int seed) {
      int n = seed * 10
      return coro func() [n] {
        yield()
        trace(""n="" + (string)n + "";"")
      }
    }

    coro func test() {
      coro func() fn = make(4)
      yield run(fn)
      yield run(fn)
    }
    ", "test");
  }

  //NOTE: a copy is read when the lambda is made, not when it runs
  [Fact]
  public void TestCopyCaptureIsReadAtCreation()
  {
    AssertSameTrace(@"
    coro func run(coro func() fn) {
      yield fn()
    }

    coro func test() {
      int n = 1
      coro func() fn = coro func() [n] {
        yield()
        trace(""saw="" + (string)n + "";"")
      }
      n = 99
      yield run(fn)
      trace(""n="" + (string)n + "";"")
    }
    ", "test");
  }

  //NOTE: a plain func has no frame for a coro lambda to reach through, so a by reference
  //      capture moves into a holder both point at - later writes are visible either way
  [Fact]
  public void TestCoroLambdaCapturingByRefInAPlainFunc()
  {
    AssertSameTrace(@"
    coro func run(coro func() fn) {
      yield fn()
    }

    func coro func() make() {
      int n = 1
      coro func() fn = coro func() {
        yield()
        trace(""saw="" + (string)n + "";"")
        n = n + 10
      }
      n = 5
      return fn
    }

    coro func test() {
      coro func() fn = make()
      yield run(fn)
      yield run(fn)
    }
    ", "test");
  }

  //NOTE: what follows a defer is a scope of its own, so a second one in the same block nests
  //      inside the first - which is also what makes them unwind in reverse
  [Fact]
  public void TestSeveralDefersInOneBlock()
  {
    AssertSameTrace(@"
    coro func test() {
      defer { trace(""~1;"") }
      trace(""a;"")
      yield()
      defer { trace(""~2;"") }
      trace(""b;"")
      defer { trace(""~3;"") }
      yield()
      trace(""c;"")
    }
    ", "test");
  }

  [Fact]
  public void TestSeveralDefersInAPlainFunc()
  {
    AssertSameTrace(@"
    func work() {
      defer { trace(""~1;"") }
      trace(""a;"")
      defer { trace(""~2;"") }
      trace(""b;"")
    }

    coro func test() {
      work()
      yield()
      trace(""done;"")
    }
    ", "test");
  }

  [Fact]
  public void TestSeveralDefersInALoopBody()
  {
    AssertSameTrace(@"
    coro func test() {
      for(int i = 0; i < 2; i++) {
        defer { trace(""~a"" + (string)i + "";"") }
        trace(""x"" + (string)i + "";"")
        defer { trace(""~b"" + (string)i + "";"") }
        yield()
      }
      trace(""done;"")
    }
    ", "test");
  }

  //NOTE: BHL returns several values by pushing them in reverse, so popping gives them back
  //      in order - a C# tuple holds them on the way out
  [Fact]
  public void TestMultiReturn()
  {
    AssertSame(@"
    func int,int split(int v) {
      return v / 10, v % 10
    }

    func int test(int k) {
      int hi, int lo = split(k)
      return hi * 1000 + lo
    }
    ", "test", 47);
  }

  [Fact]
  public void TestMultiReturnMixedTypes()
  {
    AssertSameTrace(@"
    func int,string,bool describe(int v) {
      return v * 2, ""n"" + (string)v, v > 0
    }

    coro func test() {
      int n, string s, bool b = describe(3)
      trace((string)n + "";"" + s + "";"" + (string)b + "";"")
      yield()
      int n2, string s2, bool b2 = describe(0)
      trace((string)n2 + "";"" + s2 + "";"" + (string)b2 + "";"")
    }
    ", "test");
  }

  //NOTE: inside a frame the tuple lands in a field, since it may cross a suspension
  [Fact]
  public void TestMultiReturnInsideACoro()
  {
    AssertSameTrace(@"
    func int,int split(int v) {
      return v / 10, v % 10
    }

    coro func test() {
      for(int i = 0; i < 2; i++) {
        yield()
        int hi, int lo = split(47 + i)
        trace((string)hi + ""/"" + (string)lo + "";"")
      }
    }
    ", "test");
  }

  //NOTE: a do-while never pushed a continue label, so a continue in one underflowed
  [Fact]
  public void TestContinueInADoWhile()
  {
    AssertSame(@"
    func int test(int k) {
      int s = 0
      int i = 0
      do {
        i = i + 1
        if(i == 2) {
          continue
        }
        s = s + i
      } while(i < k)
      return s
    }
    ", "test", 5);
  }

  //NOTE: a lambda body is emitted inline, so it needs its own expression stack - otherwise
  //      it can consume what the surrounding call already pushed
  [Fact]
  public void TestLambdaArgAfterAnotherArg()
  {
    AssertSameTrace(@"
    func run(int n, func() fn) {
      trace((string)n + "";"")
      fn()
    }

    coro func test() {
      int k = 3
      run(7, func() [k] {
        trace(""in"" + (string)k + "";"")
      })
      yield()
      trace(""done;"")
    }
    ", "test");
  }

  //NOTE: the frame's double channel can't carry several values, so they ride on a field of
  //      the frame and the caller reads them off it
  [Fact]
  public void TestCoroReturningSeveralValues()
  {
    AssertSameTrace(@"
    coro func int,string split(int v) {
      yield()
      return v / 10, ""r"" + (string)(v % 10)
    }

    coro func test() {
      int hi, string s = yield split(47)
      trace((string)hi + "";"" + s + "";"")
      int hi2, string s2 = yield split(82)
      trace((string)hi2 + "";"" + s2 + "";"")
    }
    ", "test");
  }

  //NOTE: C# takes only a constant as a parameter default, so one that needs evaluating is
  //      built by each call site that leaves the argument out
  [Fact]
  public void TestDefaultArgThatIsACall()
  {
    AssertSameTrace(@"
    func int seed() {
      trace(""seed;"")
      return 7
    }

    func int add(int a, int b = seed()) {
      return a + b
    }

    coro func test() {
      trace((string)add(1) + "";"")
      trace((string)add(1, 2) + "";"")
      yield()
      trace((string)add(10) + "";"")
    }
    ", "test");
  }

  //NOTE: an else-if whose condition needs statements can't stay an else-if - they would land
  //      between the closing brace and the else
  [Fact]
  public void TestElseIfWithACallInTheCondition()
  {
    AssertSameTrace(@"
    func bool check(int v, int want) {
      trace(""c"" + (string)want + "";"")
      return v == want
    }

    coro func test() {
      for(int i = 1; i <= 3; i++) {
        if(check(i, 1)) {
          trace(""one;"")
        } else if(check(i, 2)) {
          trace(""two;"")
        } else if(check(i, 3)) {
          trace(""three;"")
        } else {
          trace(""none;"")
        }
        yield()
      }
    }
    ", "test");
  }

  //NOTE: a namespace keeps two funcs of the same name apart in BHL, and the emitter flattens
  //      everything into one class - so the later one is renamed and its callers follow
  [Fact]
  public void TestSameFuncNameInTwoNamespaces()
  {
    AssertSame(@"
    namespace a {
      func int pick() {
        return 1
      }
    }

    namespace b {
      func int pick() {
        return 2
      }
    }

    func int test(int k) {
      return a.pick() * 100 + b.pick() * 10 + k
    }
    ", "test", 3);
  }

  //NOTE: BHL's int is a long and List<T> takes an int index
  [Fact]
  public void TestArrayRemoveAtAndInsert()
  {
    AssertSame(@"
    func int test(int k) {
      []int xs = [1, 2, 3, 4]
      xs.RemoveAt(k)
      xs.Insert(k, 9)
      xs.Add(7)
      int s = 0
      foreach(int x in xs) {
        s = s * 10 + x
      }
      return s * 10 + xs.IndexOf(9)
    }
    ", "test", 1);
  }

  //NOTE: two sibling scopes may both declare 'i' and they are different variables, which one
  //      C# method body can't say twice
  [Fact]
  public void TestSameLocalNameInSiblingScopes()
  {
    AssertSame(@"
    func int test(int k) {
      int s = 0
      if(k > 0) {
        int i = 1
        s = s + i
      } else {
        int i = 2
        s = s + i
      }
      {
        int i = 10
        s = s + i
      }
      for(int i = 0; i < 2; i++) {
        s = s + 100
      }
      return s
    }
    ", "test", 1);
  }

  [Fact]
  public void TestSameLocalNameInSiblingScopesInACoro()
  {
    AssertSameTrace(@"
    coro func test() {
      if(true) {
        int i = 1
        trace((string)i + "";"")
      }
      yield()
      {
        string i = ""x""
        trace(i + "";"")
      }
    }
    ", "test");
  }

  //NOTE: drm's shape - a branch breaks the loop around the paral, which is a frame away, so
  //      it raises a flag the driver checks after the losers have unwound
  [Fact]
  public void TestBreakFromAParalBranch()
  {
    AssertSameTrace(@"
    coro func test() {
      int n = 0
      while(n < 5) {
        n = n + 1
        trace(""n"" + (string)n + "";"")
        paral {
          {
            yield()
            yield()
            yield()
            trace(""slow;"")
          }
          {
            defer { trace(""~b;"") }
            yield()
            if(n == 2) {
              break
            }
            yield()
            yield()
          }
        }
        trace(""after;"")
      }
      trace(""end"" + (string)n + "";"")
    }
    ", "test");
  }

  [Fact]
  public void TestBreakFromAParalAllBranch()
  {
    AssertSameTrace(@"
    coro func test() {
      int n = 0
      while(n < 4) {
        n = n + 1
        paral_all {
          {
            yield()
            trace(""a"" + (string)n + "";"")
          }
          {
            yield()
            if(n == 2) {
              break
            }
            trace(""b"" + (string)n + "";"")
          }
        }
        trace(""round;"")
      }
      trace(""end"" + (string)n + "";"")
    }
    ", "test");
  }

  //NOTE: captured by reference, but nothing writes it again - so a copy says the same thing
  //      and the holder a plain func would otherwise allocate isn't needed
  [Fact]
  public void TestReadOnlyCaptureNeedsNoHolder()
  {
    string bhl = @"
    coro func run(coro func() fn) {
      yield fn()
    }

    func coro func() make(int seed) {
      int n = seed * 10
      return coro func() {
        yield()
        trace(""n="" + (string)n + "";"")
      }
    }

    coro func test() {
      yield run(make(4))
      yield run(make(7))
    }
    ";

    var parse_ts = new Types();
    BindTrace(parse_ts, new StringBuilder());
    var src = CsEmitter.Emit(Parse(bhl, parse_ts).result.ast, "BhlScript",
      Parse(bhl, new Types()).result.module.ns);
    Assert.DoesNotContain("__Cap", src);

    AssertSameTrace(bhl, "test");
  }

  //NOTE: and when something does write it again, the holder is still there
  [Fact]
  public void TestRewrittenCaptureStillUsesAHolder()
  {
    string bhl = @"
    coro func run(coro func() fn) {
      yield fn()
    }

    func coro func() make() {
      int n = 1
      coro func() fn = coro func() {
        yield()
        trace(""n="" + (string)n + "";"")
      }
      n = 5
      return fn
    }

    coro func test() {
      yield run(make())
    }
    ";

    var parse_ts = new Types();
    BindTrace(parse_ts, new StringBuilder());
    var src = CsEmitter.Emit(Parse(bhl, parse_ts).result.ast, "BhlScript",
      Parse(bhl, new Types()).result.module.ns);
    Assert.Contains("__Cap", src);

    AssertSameTrace(bhl, "test");
  }

  void AssertSame(string bhl, string func_name, params double[] args)
  {
    var r = RunBoth(bhl, func_name, args);
    Assert.True(r.vm == r.cs,
      $"VM gave {r.vm}, generated C# gave {r.cs}\n--- generated ---\n{r.src}");
  }

  [Fact]
  public void TestArithmeticAndLocals()
  {
    AssertSame(@"
    func int test(int x) {
      int a = x * 2
      int b = a - 1
      return a + b * 3
    }
    ", "test", 7);
  }

  [Fact]
  public void TestIfElseChain()
  {
    string bhl = @"
    func int test(int x) {
      if(x < 0) {
        return -1
      } else if(x == 0) {
        return 0
      } else {
        return 1
      }
    }
    ";
    AssertSame(bhl, "test", -5);
    AssertSame(bhl, "test", 0);
    AssertSame(bhl, "test", 9);
  }

  [Fact]
  public void TestWhileWithBreakAndContinue()
  {
    AssertSame(@"
    func int test(int n) {
      int s = 0
      int i = 0
      while(i < n) {
        i = i + 1
        if(i == 3) {
          continue
        }
        if(i > 6) {
          break
        }
        s = s + i
      }
      return s
    }
    ", "test", 10);
  }

  [Fact]
  public void TestRecursiveCalls()
  {
    AssertSame(@"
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

    func int test(int n) {
      return fib(n)
    }
    ", "test", 15);
  }

  [Fact]
  public void TestBoolAndComparisons()
  {
    AssertSame(@"
    func int test(int x) {
      bool a = x > 3 && x < 10
      bool b = !a || x == 42
      if(a && !b) {
        return 1
      }
      return 0
    }
    ", "test", 5);
  }

  [Fact]
  public void TestClassFieldsAndMethods()
  {
    AssertSame(@"
    class Foo {
      int x
      int y

      func int sum() {
        return this.x + this.y
      }
    }

    func int test(int k) {
      Foo f = new Foo
      f.x = k
      f.y = k * 2
      return f.sum()
    }
    ", "test", 5);
  }

  [Fact]
  public void TestArrayLiteralIndexAndCount()
  {
    AssertSame(@"
    func int test(int k) {
      []int a = [1,2,3]
      a.Add(k)
      int s = 0
      int i = 0
      while(i < a.Count) {
        s = s * 10 + a[i]
        i = i + 1
      }
      return s
    }
    ", "test", 9);
  }

  [Fact]
  public void TestArrayOfClasses()
  {
    AssertSame(@"
    class Item {
      int n
    }

    func int test(int k) {
      []Item items = []
      int i = 0
      while(i < 3) {
        Item it = new Item
        it.n = i + k
        items.Add(it)
        i = i + 1
      }

      int s = 0
      int j = 0
      while(j < items.Count) {
        s = s + items[j].n
        j = j + 1
      }
      return s
    }
    ", "test", 10);
  }

  [Fact]
  public void TestLambdaCapturingALocal()
  {
    AssertSame(@"
    func int apply(func int(int) fn, int v) {
      return fn(v)
    }

    func int twice(int x) { return x * 2 }

    func int test(int k) {
      func int(int) f = func int(int a) { return a + k }
      return apply(f, 1) + apply(twice, 3)
    }
    ", "test", 10);
  }

  [Fact]
  public void TestFuncPtrStoredAndCalled()
  {
    AssertSame(@"
    func int add(int a, int b) { return a + b }

    func int test(int k) {
      func int(int,int) f = add
      int s = f(k, 1)
      func int(int) g = func int(int x) { return f(x, x) }
      return s + g(k)
    }
    ", "test", 7);
  }

  [Fact]
  public void TestInheritanceAndVirtualDispatch()
  {
    AssertSame(@"
    class Base {
      int a
      virtual func int get() { return this.a }
    }

    class Child : Base {
      int b
      override func int get() { return this.a + this.b }
    }

    func int ask(Base x) { return x.get() }

    func int test(int k) {
      Child c = new Child
      c.a = k
      c.b = 100
      Base b = new Base
      b.a = 1
      return ask(c) + ask(b)
    }
    ", "test", 5);
  }

  [Fact]
  public void TestInterfaceDispatch()
  {
    AssertSame(@"
    interface IThing {
      func int val()
    }

    class Thing : IThing {
      int n
      func int val() { return this.n }
    }

    func int ask(IThing t) { return t.val() }

    func int test(int k) {
      Thing t = new Thing
      t.n = k
      return ask(t)
    }
    ", "test", 42);
  }

  //NOTE: a call made for its side effect, whose value BHL drops off its stack - a C#
  //      expression that nobody consumes is emitted nowhere at all
  [Fact]
  public void TestCallWhoseResultIsDiscarded()
  {
    AssertSameTrace(@"
    class Box {
      int n

      func int bump(int by) {
        this.n = this.n + by
        trace(""b"" + (string)by + "";"")
        return this.n
      }
    }

    func int side(Box b) {
      b.bump(5)
      return 0
    }

    coro func test() {
      Box b = new Box
      b.bump(1)
      side(b)
      b.bump(2)
      trace(""n="" + (string)b.n + "";"")
    }
    ", "test");
  }

  //NOTE: BHL lowers a foreach over a map onto $Enumerator/Next/Current, which C# spells as
  //      GetEnumerator()/MoveNext()/Current and hands back a pair rather than a tuple
  [Fact]
  public void TestForeachOverAMap()
  {
    AssertSameTrace(@"
    coro func test() {
      [string]int m = []
      m[""a""] = 1
      m[""b""] = 2
      m[""c""] = 3
      int sum = 0
      string keys = """"
      foreach(string k, int v in m) {
        keys = keys + k
        sum = sum + v
        yield()
      }
      trace(keys + "":"" + (string)sum)
    }
    ", "test");
  }

  [Fact]
  public void TestMapLiteralAndLookup()
  {
    AssertSame(@"
    func int test(int k) {
      [string]int m = []
      m[""a""] = 1
      m[""b""] = 2
      m[""c""] = k
      return m[""a""] * 100 + m[""b""] * 10 + m[""c""]
    }
    ", "test", 7);
  }

  [Fact]
  public void TestEnums()
  {
    AssertSame(@"
    enum Color {
      Red = 1
      Green = 2
      Blue = 7
    }

    func int test(int k) {
      Color c = Color.Blue
      if(c == Color.Blue) {
        return (int)c + k
      }
      return 0
    }
    ", "test", 3);
  }

  [Fact]
  public void TestAsAndIs()
  {
    AssertSame(@"
    class Base { int a }
    class Foo : Base { int x }

    func int check(Base b) {
      if(b is Foo) {
        Foo f = b as Foo
        return f.x
      }
      return -1
    }

    func int test(int k) {
      Foo f = new Foo
      f.x = k
      Base plain = new Base
      return check(f) * 10 + check(plain)
    }
    ", "test", 4);
  }

  [Fact]
  public void TestRefArgs()
  {
    AssertSame(@"
    func bump(ref int v, int by) {
      v = v + by
    }

    func int test(int k) {
      int n = k
      bump(ref n, 5)
      bump(ref n, 5)
      return n
    }
    ", "test", 1);
  }

  //NOTE: what the slice refuses, so the boundary is explicit rather than a mystery crash
  //NOTE: coro scripts are compared by what they trace, the way the VM tests assert
  //NOTE: the same comparison against the async style - what a hand written CoroLite port
  //      would look like, rather than a frame the emitter steps itself
  void AssertSameTraceAsync(string bhl, string func_name)
  {
    var cs_log = new StringBuilder();
    var parse_ts = new Types();
    BindTrace(parse_ts, cs_log);
    var res = Parse(bhl, parse_ts).result;

    var vm_log = new StringBuilder();
    var vm = MakeVM(bhl, ts => BindTrace(ts, vm_log));
    var vm_fb = Execute(vm, func_name);
    double vm_res = vm_fb.Stack.sp > 0 ? vm_fb.Stack.Pop().num : 0;
    CommonChecks(vm);

    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns,
      style: CsEmitter.Style.Async);
    if(System.Environment.GetEnvironmentVariable("DUMP_ASYNC") != null)
      System.Console.WriteLine(src);
    var gen = CompileCs(src).GetType("BhlScript");
    BindNatives(gen, parse_ts);

    double cs_res = 0;
    var node = gen.GetMethod(func_name).Invoke(null, new object[0]);
    if(node is CoroLite.Coro<long> cl)
      cs_res = cl.Drain();
    else
    {
      var n = (CoroLite.Node)node;
      int guard = 0;
      while(n.Tick())
      {
        if(++guard > 100000)
          throw new Exception("the generated coro never finished");
      }
    }

    Assert.True(vm_log.ToString() == cs_log.ToString(),
      $"VM traced '{vm_log}', generated C# traced '{cs_log}'\n--- generated ---\n{src}");
    Assert.True(vm_res == cs_res,
      $"VM returned {vm_res}, generated C# returned {cs_res}\n--- generated ---\n{src}");
  }

  [Fact]
  public void TestAsyncStyleYields()
  {
    AssertSameTraceAsync(@"
    coro func int inner(int n) {
      trace(""a;"")
      yield()
      trace(""b;"")
      return n*2
    }

    coro func int test() {
      trace(""s;"")
      int r = yield inner(21)
      trace(""e;"")
      return r
    }
    ", "test");
  }

  [Fact]
  public void TestAsyncStyleParalAllAndDefer()
  {
    AssertSameTraceAsync(@"
    coro func slow(string tag, int n) {
      defer { trace(""~"" + tag + "";"") }
      for(int i = 0; i < n; i++) {
        trace(tag + "";"")
        yield()
      }
    }

    coro func int test() {
      defer { trace(""~t;"") }
      paral_all {
        yield slow(""a"", 2)
        yield slow(""b"", 3)
      }
      trace(""done;"")
      return 7
    }
    ", "test");
  }

  [Fact]
  public void TestAsyncStyleParalFirstWins()
  {
    AssertSameTraceAsync(@"
    coro func slow(string tag, int n) {
      for(int i = 0; i < n; i++) {
        trace(tag + "";"")
        yield()
      }
    }

    coro func int test() {
      paral {
        yield slow(""a"", 5)
        yield slow(""b"", 2)
      }
      trace(""after;"")
      return 1
    }
    ", "test");
  }

  void AssertSameTrace(string bhl, string func_name)
  {
    //NOTE: the AST has to be built with the same bindings the VM gets, or unresolved calls
    //      simply aren't in it
    var cs_log = new StringBuilder();
    //NOTE: the generated code calls this very binding, so it gets the Types the AST was
    //      built against rather than a shadow copy
    var parse_ts = new Types();
    BindTrace(parse_ts, cs_log);
    var res = Parse(bhl, parse_ts).result;
    var ast = res.ast;
    var ns = res.module.ns;

    var vm_log = new StringBuilder();
    var vm = MakeVM(bhl, ts => BindTrace(ts, vm_log));
    var vm_fb = Execute(vm, func_name);
    double vm_res = vm_fb.Stack.sp > 0 ? vm_fb.Stack.Pop().num : 0;
    CommonChecks(vm);

    var src = CsEmitter.Emit(ast, "BhlScript", ns);
    var asm = CompileCs(src);
    var gen = asm.GetType("BhlScript");
    BindNatives(gen, parse_ts);

    var ret = new BhlRuntime.Ret();
    var co = (IEnumerator<BhlRuntime.Tick>)gen.GetMethod(func_name).Invoke(null, new object[] { ret });
    BhlRuntime.Run(co, ret);

    Assert.True(vm_log.ToString() == cs_log.ToString(),
      $"VM traced '{vm_log}', generated C# traced '{cs_log}'\n--- generated ---\n{src}");
    Assert.True(vm_res == ret.val,
      $"VM returned {vm_res}, generated C# returned {ret.val}\n--- generated ---\n{src}");
  }

  [Fact]
  public void TestYieldAndDefer()
  {
    AssertSameTrace(@"
    coro func test() {
      defer {
        trace(""~;"")
      }
      trace(""a;"")
      yield()
      trace(""b;"")
    }
    ", "test");
  }

  [Fact]
  public void TestParalWithForInABranchAndDefer()
  {
    AssertSameTrace(@"
    coro func test()
    {
      paral {
        {
          yield()
          yield()
          yield()
        }
        {
          for(int i = 0; i < 3; i++) {
            defer {
              trace((string)i+""~;"")
            }
            trace((string)i+"";"")
            yield()
          }
        }
      }
    }
    ", "test");
  }

  [Fact]
  public void TestParalAllWaitsForBoth()
  {
    AssertSameTrace(@"
    coro func test()
    {
      paral_all {
        {
          yield()
          trace(""a;"")
        }
        {
          yield()
          yield()
          trace(""b;"")
        }
      }
      trace(""done;"")
    }
    ", "test");
  }

  [Fact]
  public void TestCoroCallingCoro()
  {
    AssertSameTrace(@"
    coro func sub(int n) {
      defer { trace(""~sub;"") }
      trace(""sub;"")
      yield()
    }

    coro func test() {
      trace(""a;"")
      yield sub(1)
      trace(""b;"")
    }
    ", "test");
  }

  [Fact]
  public void TestUnsupportedIsReported()
  {
    //NOTE: a field can't hold a ref, and C# won't take one on an iterator either, so a coro
    //      func with a ref arg has no lowering at all
    var ast = Parse(@"
    coro func bump(ref int x) {
      x = x + 1
    }
    ", new Types()).result.ast;

    var e = Assert.Throws<CsEmitter.NotSupported>(() => CsEmitter.Emit(ast));
    Assert.Contains("ref arg", e.Message);
  }

  [Fact]
  public void TestPureScriptNeedsNothingFromBhl()
  {
    var ts = new Types();
    var res = Parse(@"
    func int test(int x)
    {
      int s = 0
      foreach(int i in []int{1, 2, 3}) {
        s = s + i * x
      }
      return s
    }
    ", ts).result;

    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    Assert.DoesNotContain("bhl.", src);
    Assert.DoesNotContain("__BindNatives", src);
  }
}
