using System;
using System.Text;
using bhl;
using bhl.spike.clr;
using Xunit;
using Xunit.Abstractions;

// One declaration driving both backends: these are plain C# methods, with no binding written
// for them. The VM reaches them through a generated stack shim, the emitter calls them
// outright. Both are compared against each other here.
public class TestCLRNatives : BHL_TestBase
{
  readonly ITestOutputHelper _o;
  public TestCLRNatives(ITestOutputHelper o) { _o = o; }

  public static class Host
  {
    public static StringBuilder log = new StringBuilder();

    public static double nat_add(double a, double b) { return a + b; }

    public static long nat_clamp(long v, long lo, long hi) { return v < lo ? lo : (v > hi ? hi : v); }

    public static string nat_join(string a, string b) { return a + b; }

    public static bool nat_even(long v) { return v % 2 == 0; }

    [BhlFunc("trace")]
    public static void nat_trace(string s) { log.Append(s); }
  }

  static void RegisterAll(Types ts)
  {
    BhlNatives.RegisterClass(ts, typeof(Unit));
    BhlNatives.RegisterClass(ts, typeof(Pair));
    BhlNatives.Register(ts, typeof(Host));
    BhlNatives.Register(ts, typeof(UnitExt));
    //NOTE: every member is defined by now, so the classes can be set up
    BhlNatives.Finish(ts);
  }

  (double vm, double cs, string src) RunBoth(string bhl, string fn, params double[] args)
  {
    var ts = new Types();
    RegisterAll(ts);
    var res = Parse(bhl, ts).result;
    //NOTE: round tripped through JSON, which is how BindGen would hand it over
    var manifest = NativeManifest.FromJson(BhlNatives.ManifestOf(ts).ToJson());
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, manifest);

    Host.log.Clear();
    var vm = MakeVM(bhl, t => RegisterAll(t));
    var fb = args.Length == 0
      ? Execute(vm, fn)
      : Execute(vm, fn, Array.ConvertAll(args, a => Val.NewFlt(a)));
    double vm_res = fb.Stack.sp > 0 ? fb.Stack.Pop().num : 0;
    string vm_log = Host.log.ToString();
    CommonChecks(vm);

    var t2 = CompileCs(src);
    t2.GetMethod("__BindNatives").Invoke(null, new object[] { ts });

    Host.log.Clear();
    var ps = t2.GetMethod(fn).GetParameters();
    var boxed = new object[args.Length];
    for(int i = 0; i < args.Length; ++i)
      boxed[i] = Convert.ChangeType(args[i], ps[i].ParameterType);
    double cs_res = Convert.ToDouble(t2.GetMethod(fn).Invoke(null, boxed) ?? 0.0);

    Assert.True(vm_log == Host.log.ToString(),
      $"VM traced '{vm_log}', generated C# traced '{Host.log}'\n{src}");
    return (vm_res, cs_res, src);
  }

  static Type CompileCs(string src)
  {
    return TestCLREmitter.CompileCs(src).GetType("Gen");
  }

  void AssertSame(string bhl, string fn, params double[] args)
  {
    var r = RunBoth(bhl, fn, args);
    Assert.True(r.vm == r.cs, $"VM {r.vm}, generated C# {r.cs}\n{r.src}");
  }

  [Fact]
  public void TestCallsPlainCsMethods()
  {
    AssertSame(@"
    func float test(int k) {
      float s = nat_add((float)k, 0.5)
      int c = nat_clamp(k * 100, 0, 7)
      if(nat_even(k)) {
        trace(nat_join(""even"", "";""))
      } else {
        trace(nat_join(""odd"", "";""))
      }
      return s + (float)c
    }
    ", "test", 4);
  }

  [Fact]
  public void TestNativeFromACoro()
  {
    AssertSame(@"
    coro func float work(int k) {
      yield()
      trace(nat_join(""w"", "";""))
      return nat_add((float)k, 1)
    }

    func float test(int k) {
      return 0
    }
    ", "test", 1);
  }

  //NOTE: nobody wrote a binding for System.Math, and nobody annotated it either
  [Fact]
  public void TestCallsTheBclWithNoBindingAtAll()
  {
    var ts = new Types();
    BhlNatives.Register(ts, typeof(Math));
    BhlNatives.Register(ts, typeof(Host));

    string bhl = @"
    func float test(float k) {
      return Sqrt(k) + Floor(2.7)
    }
    ";

    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));
    Assert.Contains("System.Math.Sqrt(", src);

    var vm = MakeVM(bhl, t => { BhlNatives.Register(t, typeof(Math)); BhlNatives.Register(t, typeof(Host)); });
    double vm_res = Execute(vm, "test", Val.NewFlt(16)).Stack.Pop().num;
    CommonChecks(vm);

    var t2 = CompileCs(src);
    t2.GetMethod("__BindNatives").Invoke(null, new object[] { ts });
    double cs_res = Convert.ToDouble(t2.GetMethod("test").Invoke(null, new object[] { 16.0 }));

    Assert.Equal(Math.Sqrt(16) + Math.Floor(2.7), vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  // Nobody wrote a binding for this either - it's just a C# class.
  public class Unit
  {
    public double hp;
    public string name = "";
    public long Level { get; set; }

    public double Damage(double amount)
    {
      hp = hp - amount;
      return hp;
    }

    public string Describe() { return name + ":" + hp; }

    //NOTE: the BHL name differs from the C# one, which is what [BhlNative] does in UnityBHL
    [BhlFunc("Heal")]
    public double Restore(double amount) { hp = hp + amount; return hp; }
  }

  public struct Pair
  {
    public double a;
    public double b;

    public double Sum() { return a + b; }
  }

  [Fact]
  public void TestInstanceClassFieldsAndMethods()
  {
    AssertSame(@"
    func float test(int k) {
      Unit u = new Unit
      u.hp = 100
      u.name = ""orc""
      u.Level = (int)k
      float left = u.Damage((float)k * 10)
      trace(u.Describe() + "";"")
      return left + (float)u.Level
    }
    ", "test", 3);
  }

  [Fact]
  public void TestNativeStruct()
  {
    AssertSame(@"
    func float test(int k) {
      Pair p = new Pair
      p.a = (float)k
      p.b = 2
      return p.Sum()
    }
    ", "test", 5);
  }

  [Fact]
  public void TestNativeTypeFlowsThroughCsCode()
  {
    var r = RunBoth(@"
    func float test(int k) {
      Unit u = new Unit
      u.hp = (float)k
      return u.Damage(1)
    }
    ", "test", 9);

    //NOTE: the generated code names the real C# type and its real members
    Assert.Contains("TestCLRNatives.Unit v_u = new TestCLRNatives.Unit()", r.src);
    Assert.Contains("v_u.Damage(", r.src);
    Assert.Contains("v_u.hp =", r.src);
  }

  // A static helper over a type it doesn't own - no member is added to Unit itself.
  public static class UnitExt
  {
    [BhlSelf]
    public static double Boost(Unit self, double by)
    {
      self.hp = self.hp * by;
      return self.hp;
    }
  }

  //NOTE: the same type and member name mean different C# depending on the kind
  [Fact]
  public void TestSelfArgIsSpelledAsAStaticCall()
  {
    var ts = new Types();
    RegisterAll(ts);

    var json = BhlNatives.ManifestOf(ts).ToJson();
    Assert.Contains("\"bhl\": \"Unit.Boost\"", json);
    Assert.Contains("\"kind\": \"self_arg\"", json);

    var r = RunBoth(@"
    func float test(int k) {
      Unit u = new Unit
      u.hp = (float)k
      return u.Boost(3)
    }
    ", "test", 4);

    //NOTE: BHL calls it on the instance, C# passes the instance in
    Assert.Contains("UnitExt.Boost(v_u, 3", r.src);
    Assert.DoesNotContain("v_u.Boost(", r.src);
  }

  //NOTE: a kind the emitter can carry but not yet spell gets refused rather than guessed at
  [Fact]
  public void TestUnsupportedKindIsRefused()
  {
    var ts = new Types();
    RegisterAll(ts);

    var manifest = BhlNatives.ManifestOf(ts);
    var hit = manifest.Find("Unit.Damage");
    hit.kind = NativeManifest.Kind.Coro;

    var res = Parse(@"
    func float test(int k) {
      Unit u = new Unit
      return u.Damage(1)
    }
    ", ts).result;

    Assert.Throws<CsEmitter.NotSupported>(
      () => CsEmitter.Emit(res.ast, "Gen", res.module.ns, manifest));
  }

  //NOTE: the emitter needs nothing but the manifest - no reflection, no symbols, which is how
  //      BindGen can drive it from another repo entirely
  [Fact]
  public void TestManifestCarriesTheRename()
  {
    var ts = new Types();
    RegisterAll(ts);

    var json = BhlNatives.ManifestOf(ts).ToJson();
    Assert.Contains("\"bhl\": \"Unit.Heal\"", json);
    Assert.Contains("\"member\": \"Restore\"", json);

    var r = RunBoth(@"
    func float test(int k) {
      Unit u = new Unit
      u.hp = 10
      return u.Heal((float)k)
    }
    ", "test", 5);

    //NOTE: BHL calls Heal, the generated C# calls Restore
    Assert.Contains("v_u.Restore(", r.src);
    Assert.DoesNotContain(".Heal(", r.src);
  }

  //NOTE: the friction that matters - .NET overloads by signature and BHL doesn't, so a name
  //      carrying more than one usable overload is left out rather than guessed at
  [Fact]
  public void TestOverloadedNamesAreLeftOut()
  {
    var ts = new Types();
    BhlNatives.Register(ts, typeof(Math));

    //NOTE: Math.Abs has a double and a long overload, both of which map onto BHL types
    Assert.Null(ts.ns.Resolve("Abs"));
    //NOTE: Math.Floor's other overload is decimal, which doesn't map, so one is left
    Assert.NotNull(ts.ns.Resolve("Floor"));
  }

  [Fact]
  public void TestGeneratedCallIsDirect()
  {
    var r = RunBoth(@"
    func float test(int k) {
      return nat_add((float)k, 1)
    }
    ", "test", 2);

    //NOTE: the point of the exercise - no stack, no Val, no marshalling in the output
    Assert.Contains("TestCLRNatives.Host.nat_add(", r.src);
    Assert.DoesNotContain("Natives.PushFlt", r.src);
  }
}
