using System;
using System.Linq;
using bhl;
using bhl.spike.clr;
using Xunit;

// No bindings and no registration: a name the script mentions is looked up in .NET metadata
// and turned into symbols on the spot, the way F# reaches C#. The VM gets shims, the emitter
// writes the real type - see BhlNatives.EnableLazy.
public class TestCLRLazy : BHL_TestBase
{
  public class Ship
  {
    public double hull;
    public string tag = "";

    public double Hit(double dmg) { hull = hull - dmg; return hull; }
  }

  public class Dock
  {
    public double slots;
  }

  [Fact]
  public void TestTypeNobodyRegisteredResolvesFromMetadata()
  {
    string bhl = @"
    func float test(int k) {
      Ship s = new Ship
      s.hull = 10
      s.tag = ""alpha""
      return s.Hit((float)k)
    }
    ";

    var vm = MakeVM(bhl, t => BhlNatives.EnableLazy(t, typeof(TestCLRLazy)));
    double vm_res = Execute(vm, "test", Val.NewFlt(3)).Stack.Pop().num;
    CommonChecks(vm);

    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(TestCLRLazy));
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));

    //NOTE: the generated code names the real C# type, no marshalling anywhere
    Assert.Contains("TestCLRLazy.Ship v_s = new TestCLRLazy.Ship()", src);
    Assert.Contains("v_s.Hit(", src);

    var gen = TestCLREmitter.CompileCs(src).GetType("Gen");
    gen.GetMethod("__BindNatives").Invoke(null, new object[] { ts });
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 3L }));

    Assert.Equal(7, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  //NOTE: native symbols are addressed by position, so what the compiler discovered and what
  //      the runtime registers have to be the same list in the same order
  [Fact]
  public void TestDiscoveryOrderFollowsTheScript()
  {
    string bhl = @"
    func float test() {
      Dock d = new Dock
      d.slots = 2
      Ship s = new Ship
      s.hull = 1
      return d.slots + s.hull
    }
    ";

    var a = new Types();
    BhlNatives.EnableLazy(a, typeof(TestCLRLazy));
    Parse(bhl, a, throw_errors: true);

    var b = new Types();
    BhlNatives.EnableLazy(b, typeof(TestCLRLazy));
    Parse(bhl, b, throw_errors: true);

    var order_a = BhlNatives.DiscoveredIn(a).Select(t => t.Name).ToList();
    Assert.Equal(new[] { "Dock", "Ship" }, order_a);
    Assert.Equal(order_a, BhlNatives.DiscoveredIn(b).Select(t => t.Name).ToList());
  }

  //NOTE: only what the script reaches for is paid for - an unused type never becomes a symbol
  [Fact]
  public void TestUnusedTypesAreNeverMade()
  {
    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(TestCLRLazy));

    Parse(@"
    func float test() {
      Ship s = new Ship
      return s.hull
    }
    ", ts, throw_errors: true);

    Assert.Equal(new[] { "Ship" }, BhlNatives.DiscoveredIn(ts).Select(t => t.Name).ToList());
  }

  [Fact]
  public void TestAnUnknownNameIsStillAnError()
  {
    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(TestCLRLazy));

    var res = Parse(@"
    func float test() {
      Submarine s = new Submarine
      return 0
    }
    ", ts).result;

    Assert.NotEmpty(res.errors);
  }
}
