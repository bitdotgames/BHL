using System;
using bhl;
using bhl.spike.clr;
using Xunit;

// A binding parsed from C# source has no System.Type - its typeof(..) is skipped by the
// parser - so the symbol knows the BHL name and nothing else. The manifest carries the C#
// name instead, which is what lets the emitter write a call against it.
public class TestCLRNativeTypes : BHL_TestBase
{
  public class Engine
  {
    public double rpm;
    public double Rev(double by) { rpm = rpm + by; return rpm; }
  }

  //NOTE: built the way the C# source binder builds one - no native type on the symbol
  static ClassSymbolNative BindEngineWithoutItsType(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Engine", (System.Type)null,
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Engine(), type); }
    );
    ts.ns.Define(cl);

    cl.Define(new FieldSymbol(new Origin(), "rpm", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol _)
      { v.SetFlt(((Engine)ctx.obj).rpm); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol _)
      { ((Engine)ctx.obj).rpm = v.num; }
    ));

    cl.Define(new FuncSymbolNative(new Origin(), "Rev", ts.T("float"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        double by = exec.stack.PopRelease().num;
        var self = (Engine)exec.stack.PopRelease().obj;
        exec.stack.Push(Val.NewFlt(self.Rev(by)));
        return null;
      },
      new FuncArgSymbol("by", ts.T("float"))
    ));

    cl.Setup();
    return cl;
  }

  const string BHL = @"
  func float test(int k) {
    Engine e = new Engine
    e.rpm = 100
    return e.Rev((float)k)
  }
  ";

  // The same file, two ways. Read by the front end its typeof(..) is behind #if !BHL_FRONT
  // and never reaches the parser, so the symbol has no type. Compiled and run, it does - and
  // that's where the manifest can come from.
  [Fact]
  public void TestManifestFromRegisteredBindings()
  {
    var ts = new Types();
    bhl.test_cs_bindings.SampleCsBindings.Register(ts);

    var point = (ClassSymbolNative)ts.ns.Resolve("SamplePoint");
    Assert.NotNull(point.GetNativeType());

    var manifest = NativeManifest.FromJson(NativeManifest.FromTypes(ts).ToJson());

    var e = manifest.Find("SamplePoint");
    Assert.NotNull(e);
    Assert.Equal(NativeManifest.Kind.Type, e.KindOrDefault);
    Assert.Equal("bhl.test_cs_bindings.SamplePoint", e.type);
    Assert.Equal("x", manifest.Find("SamplePoint.x")?.member);
  }

  //NOTE: the field is a C# float but BHL knows it as a float, which is a double - both the
  //      write and the json init have to narrow
  [Fact]
  public void TestNarrowingIntoANativeFloatField()
  {
    string script = @"
    func float test(float k) {
      SamplePoint p = {x: 1.5}
      p.x = p.x + k
      return p.x
    }
    ";

    var ts = new Types();
    bhl.test_cs_bindings.SampleCsBindings.Register(ts);

    var manifest = NativeManifest.FromTypes(ts);
    Assert.Equal(new[] { "float" }, manifest.Find("SamplePoint.x").casts);

    var res = Parse(script, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, manifest);
    Assert.Contains("(float)", src);

    var vm = MakeVM(script, t => bhl.test_cs_bindings.SampleCsBindings.Register(t));
    double vm_res = Execute(vm, "test", Val.NewFlt(0.25)).Stack.Pop().num;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 0.25 }));

    Assert.Equal(1.75, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  //NOTE: the same bindings read as source instead - what the front end actually gets
  [Fact]
  public void TestTheSameSourceReadByTheFrontEndHasNoType()
  {
    var ts = new Types();
    new CsSourceBindings(new System.Collections.Generic.List<string>() {
      System.IO.Path.Combine(System.IO.Path.GetDirectoryName(SelfPath()),
        "cs_bindings", "sample_bindings.cs") }).Register(ts);

    var point = (ClassSymbolNative)ts.ns.Resolve("SamplePoint");
    Assert.Null(point.GetNativeType());
    Assert.Null(NativeManifest.FromTypes(ts).Find("SamplePoint"));
  }

  static string SelfPath([System.Runtime.CompilerServices.CallerFilePath] string self = "")
  {
    return self;
  }

  public enum Gear { Low = 1, High = 2 }

  //NOTE: drm's shape again - a generated wrapper that is an int only through its operators
  public struct ChipId
  {
    public int id;
    public static explicit operator ChipId(int v) { return new ChipId() { id = v }; }
    public static explicit operator int(ChipId v) { return v.id; }
  }

  public class Gearbox
  {
    public Gear gear = Gear.Low;
    public ChipId chip;
    public Gear Shift(Gear to) { gear = to; return gear; }
  }

  //NOTE: drm's shape - a C# enum member bound as a BHL int. The write narrows to the enum,
  //      the read and the result widen back to the long BHL calls an int
  static void BindGearbox(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Gearbox", typeof(Gearbox),
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Gearbox(), type); }
    );
    ts.ns.Define(cl);

    cl.Define(new FieldSymbol(new Origin(), "gear", ts.T("int"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol _)
      { v.SetNum((long)((Gearbox)ctx.obj).gear); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol _)
      { ((Gearbox)ctx.obj).gear = (Gear)v.num; }
    ));

    cl.Define(new FieldSymbol(new Origin(), "chip", ts.T("int"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol _)
      { v.SetNum((int)((Gearbox)ctx.obj).chip); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol _)
      { ((Gearbox)ctx.obj).chip = (ChipId)((int)v.num); }
    ));

    cl.Define(new FuncSymbolNative(new Origin(), "Shift", ts.T("int"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        var to = (Gear)exec.stack.PopRelease().num;
        var self = (Gearbox)exec.stack.PopRelease().obj;
        exec.stack.Push(Val.NewInt((long)self.Shift(to)));
        return null;
      },
      new FuncArgSymbol("to", ts.T("int"))
    ));

    cl.Setup();
  }

  [Fact]
  public void TestEnumMemberBoundAsAnInt()
  {
    string script = @"
    func int test(int to) {
      Gearbox g = new Gearbox
      g.gear = to
      g.chip = 9
      return g.gear + g.Shift(1) + g.chip
    }
    ";

    var ts = new Types();
    BindGearbox(ts);

    var manifest = NativeManifest.FromTypes(ts);
    var fe = manifest.Find("Gearbox.gear");
    Assert.Equal(new[] { "TestCLRNativeTypes.Gear" }, fe.casts);
    Assert.Equal("TestCLRNativeTypes.Gear", fe.ret);
    Assert.Equal("TestCLRNativeTypes.Gear", manifest.Find("Gearbox.Shift").ret);

    var res = Parse(script, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, manifest);

    var vm = MakeVM(script, t => BindGearbox(t));
    double vm_res = Execute(vm, "test", Val.NewInt(2)).Stack.Pop().num;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 2L }));

    Assert.Equal("TestCLRNativeTypes.ChipId", manifest.Find("Gearbox.chip").casts[0]);
    Assert.Equal(12, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  //NOTE: drm's shape - a native hands back an 'any' and another takes it, with the generated
  //      code never having to say what is inside
  static void BindAny(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "box", ts.T("any"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        long v = (long)exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewInt(v * 2));
        return null;
      },
      new FuncArgSymbol("v", ts.T("int"))
    ));

    ts.ns.Define(new FuncSymbolNative(new Origin(), "unbox", ts.T("int"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        var v = exec.stack.PopRelease();
        exec.stack.Push(Val.NewInt((long)v.num + 1));
        return null;
      },
      new FuncArgSymbol("v", ts.T("any"))
    ));
  }

  [Fact]
  public void TestAnyTravelsAsAVal()
  {
    string bhl = @"
    func int test(int k) {
      any boxed = box(k)
      return unbox(boxed)
    }
    ";

    var ts = new Types();
    BindAny(ts);
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    //NOTE: held as the Val, not unpacked into anything the generated code has to name
    Assert.Contains("bhl.Val v_boxed", src);

    var vm = MakeVM(bhl, t => BindAny(t));
    double vm_res = Execute(vm, "test", Val.NewInt(5)).Stack.Pop().num;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 5L }));

    Assert.Equal(11, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  [Fact]
  public void TestWideningIntoAnAny()
  {
    string bhl = @"
    func int test(int k) {
      any a = (any)k
      return unbox(a)
    }
    ";

    var ts = new Types();
    BindAny(ts);
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var vm = MakeVM(bhl, t => BindAny(t));
    double vm_res = Execute(vm, "test", Val.NewInt(4)).Stack.Pop().num;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    Assert.Equal(5, vm_res);
    Assert.Equal(vm_res, Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 4L })));
  }

  //NOTE: a native implemented as a VM coroutine - not a frame the emitter generated, so the
  //      only way to run it is the VM's own protocol
  class CoroCount : Coroutine
  {
    int left;
    long acc;

    public void Init(int n, long seed) { left = n; acc = seed; }

    public override void Tick(VM.ExecState exec)
    {
      if(left > 0)
      {
        --left;
        ++acc;
        exec.status = BHS.RUNNING;
        return;
      }
      exec.stack.Push(Val.NewInt(acc));
    }

    public override void Destruct(VM.ExecState exec) { left = 0; acc = 0; }
  }

  public class Ticker
  {
    public long seen;
  }

  static void BindCoroNatives(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "count_ticks", FuncAttrib.Coro,
      ts.T("int"), 0,
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        int n = (int)exec.stack.PopRelease().num;
        var co = CoroutinePool.New<CoroCount>(exec.vm);
        co.Init(n, 0);
        return co;
      },
      new FuncArgSymbol("n", ts.T("int"))
    ));

    var cl = new ClassSymbolNative(new Origin(), "Ticker", typeof(Ticker),
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Ticker(), type); }
    );
    ts.ns.Define(cl);

    cl.Define(new FuncSymbolNative(new Origin(), "Count", FuncAttrib.Coro, ts.T("int"), 0,
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        int n = (int)exec.stack.PopRelease().num;
        var self = (Ticker)exec.stack.PopRelease().obj;
        //NOTE: the instance has to have come off the stack for this to add up
        self.seen = self.seen + n;
        var co = CoroutinePool.New<CoroCount>(exec.vm);
        co.Init(n, self.seen);
        return co;
      },
      new FuncArgSymbol("n", ts.T("int"))
    ));

    cl.Setup();
  }

  [Fact]
  public void TestCoroutineNative()
  {
    string script = @"
    coro func int test() {
      int a = yield count_ticks(3)
      Ticker t = new Ticker
      int b = yield t.Count(2)
      int c = yield t.Count(4)
      return a + b + c
    }
    ";

    var ts = new Types();
    BindCoroNatives(ts);
    var res = Parse(script, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var vm = MakeVM(script, t => BindCoroNatives(t));
    double vm_res = Execute(vm, "test").Stack.Pop().num;
    CommonChecks(vm);

    //NOTE: the bindings reach for the VM to pool their coroutines, the way a host's do
    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    BhlRuntime.Natives.vm = vm;

    var ret = new BhlRuntime.Ret();
    var co = (System.Collections.Generic.IEnumerator<BhlRuntime.Tick>)
      gen.GetMethod("test").Invoke(null, new object[] { ret });
    BhlRuntime.Run(co, ret);

    Assert.Equal(17, vm_res);
    Assert.Equal(vm_res, ret.val);
  }

  public class Counter
  {
    public long n;
    public long Bump(long by) { n = n + by; return n; }
  }

  //NOTE: drm's shape - the BHL side declares a default the C# method hasn't got, so the
  //      binding's own shim is where the value lives
  static NativeManifest BindCounter(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Counter", typeof(Counter),
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Counter(), type); }
    );
    ts.ns.Define(cl);

    cl.Define(new FuncSymbolNative(new Origin(), "Bump", FuncAttrib.None, ts.T("int"), 1,
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        long by = args_info.IsDefaultArgUsed(0) ? 3 : (long)exec.stack.PopRelease().num;
        var self = (Counter)exec.stack.PopRelease().obj;
        exec.stack.Push(Val.NewInt(self.Bump(by)));
        return null;
      },
      new FuncArgSymbol("by", ts.T("int"))
    ));
    cl.Setup();

    //NOTE: added rather than patched - reflection cannot read a value that lives in a shim,
    //      so FromTypes leaves such a binding to the stack and only a told manifest has it
    var m = NativeManifest.FromTypes(ts);
    m.Add("Counter.Bump", NativeManifest.Kind.Member, null, "Bump",
      defaults: new[] { "3" });
    return m;
  }

  [Fact]
  public void TestNativeDefaultArgument()
  {
    string script = @"
    func int test() {
      Counter c = new Counter
      int a = c.Bump()
      return a + c.Bump(10)
    }
    ";

    var ts = new Types();
    var manifest = BindCounter(ts);
    var res = Parse(script, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, manifest);

    Assert.Contains("Bump(3)", src);

    //NOTE: built from an already compiled module, because the manifest here is hand made -
    //      the differential harness rebuilds one from the Types and cannot know the default
    var vm = MakeVM(Compile(script, t => BindCounter(t)), t => BindCounter(t));
    double vm_res = Execute(vm, "test").Stack.Pop().num;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);

    Assert.Equal(16, vm_res);
    Assert.Equal(vm_res, Convert.ToDouble(gen.GetMethod("test").Invoke(null, null)));
  }

  public struct Slot { public long n; }

  static void BindSlot(Types ts)
  {
    //NOTE: a POD travels in a holder, which is how a generated binding writes one
    var cl = new ClassSymbolNative(new Origin(), "Slot", typeof(Slot),
      delegate(VM.ExecState exec, ref Val v, IType type)
      { v = ValHolder<Slot>.NewVal(type, new Slot()); }
    );
    ts.ns.Define(cl);
    cl.Setup();

    ts.ns.Define(new FuncSymbolNative(new Origin(), "make_slot", ts.T("Slot"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        long n = (long)exec.stack.PopRelease().num;
        exec.stack.Push(ValHolder<Slot>.NewVal(cl, new Slot() { n = n }));
        return null;
      },
      new FuncArgSymbol("n", ts.T("int"))
    ));

    ts.ns.Define(new FuncSymbolNative(new Origin(), "slot_n", ts.T("int"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        var sv = exec.stack.Pop();
        var s = ValHolder<Slot>.Ref(sv);
        sv._refc?.Release();
        exec.stack.Push(Val.NewInt(s.n));
        return null;
      },
      new FuncArgSymbol("s", ts.T("Slot"))
    ));
  }

  //NOTE: drm's shape - a native class that is a C# struct, which BHL still lets you null.
  //      'default' is the one spelling that fits a struct and a class alike
  [Fact]
  public void TestNullIntoANativeStruct()
  {
    string script = @"
    func int test() {
      Slot s = null
      return slot_n(s)
    }
    ";

    var ts = new Types();
    BindSlot(ts);
    var res = Parse(script, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, NativeManifest.FromTypes(ts));

    Assert.Contains("= default;", src);

    //NOTE: it has to compile, which a 'null' into a struct does not
    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    Assert.Equal(0L, Convert.ToInt64(gen.GetMethod("test").Invoke(null, null)));
  }

  //NOTE: and a struct has no operator== either, so the nil it stands for is its default
  [Fact]
  public void TestNullComparedAgainstANativeStruct()
  {
    string script = @"
    func int test() {
      Slot a = null
      Slot b = make_slot(7)
      int n = 0
      if(a == null) {
        n = n + 1
      }
      if(b != null) {
        n = n + 2
      }
      return n
    }
    ";

    var ts = new Types();
    BindSlot(ts);
    var res = Parse(script, ts, throw_errors: true).result;
    var manifest = NativeManifest.FromTypes(ts);
    Assert.True(manifest.Find("Slot").val_type);

    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, manifest);
    Assert.Contains(".Equals(default(", src);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    Assert.Equal(3L, Convert.ToInt64(gen.GetMethod("test").Invoke(null, null)));
  }

  //NOTE: drm's shape - the name of a type in a log line, and a type dropped into an []any
  [Fact]
  public void TestTypeValueReadLikeTheVMReadsIt()
  {
    string script = @"
    func string test() {
      Type t = typeof(Widget)
      []any xs = [typeof(Widget), true, 3]
      return t.Name + "":"" + (string)xs.Count
    }
    ";

    var ts = new Types();
    BindNameOfType(ts);
    var res = Parse(script, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var vm = MakeVM(script, t => BindNameOfType(t));
    string vm_res = Execute(vm, "test").Stack.Pop().str;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);

    Assert.Equal("Widget:3", vm_res);
    Assert.Equal(vm_res, (string)gen.GetMethod("test").Invoke(null, null));
  }

  //NOTE: drm's shape - a type handed to a binding, 'yield UIAwait(typeof(MainMenuWindow))'
  static void BindNameOfType(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Widget", (System.Type)null,
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new object(), type); });
    ts.ns.Define(cl);
    cl.Setup();

    ts.ns.Define(new FuncSymbolNative(new Origin(), "type_name", ts.T("string"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        var t = (IType)exec.stack.PopRelease().obj;
        exec.stack.Push(Val.NewStr(t.GetName()));
        return null;
      },
      new FuncArgSymbol("t", ts.T("Type"))
    ));
  }

  //NOTE: the VM pushes the type symbol itself, so the generated code resolves the very same
  //      symbol at bind time and hands the binding exactly what the VM would
  [Fact]
  public void TestTypeofHandedToABinding()
  {
    string bhl = @"
    func string test() {
      return type_name(typeof(Widget))
    }
    ";

    var ts = new Types();
    BindNameOfType(ts);
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    Assert.Contains("public static bhl.IType __t0;", src);
    Assert.Contains("ResolveType(ts, \"Widget\", ns)", src);

    var vm = MakeVM(bhl, t => BindNameOfType(t));
    string vm_res = Execute(vm, "test").Stack.PopRelease().str;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    string cs_res = (string)gen.GetMethod("test").Invoke(null, null);

    Assert.Equal("Widget", vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  //NOTE: a native enum is a long on BHL's side, which is what the emitter has to write
  [Fact]
  public void TestNativeEnumIsALong()
  {
    var ts = new Types();
    var en = new EnumSymbolNative(new Origin(), "Gear", typeof(Gear));
    en.Define(new EnumItemSymbol(new Origin(), "Low", 1));
    en.Define(new EnumItemSymbol(new Origin(), "High", 2));
    ts.ns.Define(en);

    ts.ns.Define(new FuncSymbolNative(new Origin(), "shift", ts.T("int"),
      (VM.ExecState exec, FuncArgsInfo _) =>
      {
        long g = (long)exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewInt(g * 10));
        return null;
      },
      new FuncArgSymbol("g", ts.T("Gear"))
    ));

    string bhl = @"
    func int test() {
      return shift(Gear.High)
    }
    ";

    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns);

    var vm = MakeVM(bhl, t => {
      var e2 = new EnumSymbolNative(new Origin(), "Gear", typeof(Gear));
      e2.Define(new EnumItemSymbol(new Origin(), "Low", 1));
      e2.Define(new EnumItemSymbol(new Origin(), "High", 2));
      t.ns.Define(e2);
      t.ns.Define(new FuncSymbolNative(new Origin(), "shift", t.T("int"),
        (VM.ExecState exec, FuncArgsInfo _) =>
        {
          long g = (long)exec.stack.PopRelease().num;
          exec.stack.Push(Val.NewInt(g * 10));
          return null;
        },
        new FuncArgSymbol("g", t.T("Gear"))
      ));
    });
    Assert.Equal(20, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    Assert.Equal(20.0, Convert.ToDouble(gen.GetMethod("test").Invoke(null, null)));
  }

  [Fact]
  public void TestWithoutAManifestEntryItIsRefused()
  {
    var ts = new Types();
    BindEngineWithoutItsType(ts);
    var res = Parse(BHL, ts, throw_errors: true).result;

    //NOTE: the symbol can't say what it is in C#, so the emitter won't guess
    Assert.Throws<CsEmitter.NotSupported>(() => CsEmitter.Emit(res.ast, "BhlScript", res.module.ns));
  }

  [Fact]
  public void TestManifestNamesTheTypeAndItEmits()
  {
    var ts = new Types();
    BindEngineWithoutItsType(ts);

    //NOTE: what a bindings generator knows and the symbol doesn't
    var manifest = new NativeManifest();
    manifest.Add("Engine", NativeManifest.Kind.Type,
      "TestCLRNativeTypes.Engine", null);
    manifest.Add("Engine.rpm", NativeManifest.Kind.Member, null, "rpm");
    manifest.Add("Engine.Rev", NativeManifest.Kind.Member, null, "Rev");

    var res = Parse(BHL, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns,
      NativeManifest.FromJson(manifest.ToJson()));

    Assert.Contains("TestCLRNativeTypes.Engine v_e = new TestCLRNativeTypes.Engine()", src);
    Assert.Contains("v_e.Rev(", src);

    var vm = MakeVM(BHL, t => BindEngineWithoutItsType(t));
    double vm_res = Execute(vm, "test", Val.NewInt(5)).Stack.Pop().num;
    CommonChecks(vm);

    var gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    TestCLREmitter.BindNatives(gen, ts);
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 5L }));

    Assert.Equal(105, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  // drm's shape: UnityEngine.Component.GetComponent(System.Type) matches the binding by name
  // and arity, but BHL hands a type symbol to a decl taking an IType
  [Fact]
  public void TestTypeArgRulesOutNativeMember()
  {
    var ts = new Types();
    bhl.clr_test_ns.WidgetBind.Register(ts);

    var e = NativeManifest.FromTypes(ts).Find("Widget.Find");
    Assert.Equal(NativeManifest.Kind.SelfArg, e.kind);
    Assert.Equal(typeof(bhl.clr_test_ns.WidgetDecl).FullName, e.type);
  }
}

namespace bhl.clr_test_ns
{

public class Widget
{
  public Widget Find(System.Type t) { return null; }
}

public static class WidgetDecl
{
  public static Widget Find(Widget self, IType t) { return null; }
}

//NOTE: in a namespace - FindSelfArg goes by the shim's, and a global class has none
public static class WidgetBind
{
  public static void Register(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Widget", typeof(Widget));
    ts.ns.Define(cl);
    cl.Define(new FuncSymbolNative(new Origin(), "Find", ts.T("Widget"),
      (VM.ExecState exec, FuncArgsInfo _) => null,
      new FuncArgSymbol("t", ts.T("Type"))
    ));
    cl.Setup();
  }
}

}
