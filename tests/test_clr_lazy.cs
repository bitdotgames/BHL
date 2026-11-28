using System;
using System.Linq;
using bhl;
using bhl.spike.clr;
using Xunit;

namespace Game.Fleet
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

  //NOTE: the shapes a real API is written in - float and int, not double and long
  public class Turret
  {
    public float angle;
    public int ammo;

    public float Aim(float deg, int rounds)
    {
      angle = angle + deg;
      ammo = ammo - rounds;
      return angle;
    }

    public int Left() { return ammo; }
  }
}

namespace Game.Crew
{
  //NOTE: the same simple name as Game.Fleet.Ship, which is the whole point of dotted paths
  public class Ship
  {
    public double morale;
  }
}

// No bindings and no registration: a name the script mentions is looked up in .NET metadata
// and turned into symbols on the spot, the way F# reaches C#. The VM gets shims, the emitter
// writes the real type - see BhlNatives.EnableLazy.
public class TestCLRLazy : BHL_TestBase
{
  [Fact]
  public void TestTypeNobodyRegisteredResolvesFromMetadata()
  {
    string bhl = @"
    func float test(int k) {
      Game.Fleet.Ship s = new Game.Fleet.Ship
      s.hull = 10
      s.tag = ""alpha""
      return s.Hit((float)k)
    }
    ";

    var vm = MakeVM(bhl, t => BhlNatives.EnableLazy(t, typeof(Game.Fleet.Ship)));
    double vm_res = Execute(vm, "test", Val.NewFlt(3)).Stack.Pop().num;
    CommonChecks(vm);

    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));

    //NOTE: the generated code names the real C# type, no marshalling anywhere
    Assert.Contains("Game.Fleet.Ship v_s = new Game.Fleet.Ship()", src);
    Assert.Contains("v_s.Hit(", src);

    var gen = TestCLREmitter.CompileCs(src).GetType("Gen");
    gen.GetMethod("__BindNatives").Invoke(null, new object[] { ts });
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 3L }));

    Assert.Equal(7, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  //NOTE: what dotted paths buy - two types with the same simple name, both reachable
  [Fact]
  public void TestSameSimpleNameInTwoNamespaces()
  {
    string bhl = @"
    func float test() {
      Game.Fleet.Ship a = new Game.Fleet.Ship
      a.hull = 4
      Game.Crew.Ship b = new Game.Crew.Ship
      b.morale = 3
      return a.hull * 10 + b.morale
    }
    ";

    var vm = MakeVM(bhl, t => BhlNatives.EnableLazy(t, typeof(Game.Fleet.Ship)));
    Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));

    Assert.Contains("new Game.Fleet.Ship()", src);
    Assert.Contains("new Game.Crew.Ship()", src);
  }

  //NOTE: 'using' needs nothing special - it resolves a path to a namespace and links it, and
  //      a lazily made namespace is a namespace. The link carries the hook with it, so a name
  //      it has never seen still resolves through the prefix it was made with
  [Fact]
  public void TestUsingShortensThePath()
  {
    string bhl = @"
    using Game.Fleet

    func float test() {
      Ship s = new Ship
      s.hull = 9
      return s.Hit(2)
    }
    ";

    var vm = MakeVM(bhl, t => BhlNatives.EnableLazy(t, typeof(Game.Fleet.Ship)));
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));

    //NOTE: the script says Ship, the generated code still names the real type
    Assert.Contains("new Game.Fleet.Ship()", src);
  }

  [Fact]
  public void TestUsingAlias()
  {
    string bhl = @"
    using f = Game.Fleet
    using c = Game.Crew

    func float test() {
      f.Ship a = new f.Ship
      a.hull = 4
      c.Ship b = new c.Ship
      b.morale = 3
      return a.hull * 10 + b.morale
    }
    ";

    var vm = MakeVM(bhl, t => BhlNatives.EnableLazy(t, typeof(Game.Fleet.Ship)));
    Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));

    Assert.Contains("new Game.Fleet.Ship()", src);
    Assert.Contains("new Game.Crew.Ship()", src);
  }

  //NOTE: BHL's int is a C# long and its float a double, so an API written in int and float
  //      needs narrowing at the call rather than being out of reach
  [Fact]
  public void TestFloatAndIntMembers()
  {
    string bhl = @"
    using Game.Fleet

    func float test(int k) {
      Turret t = new Turret
      t.angle = 10.5
      t.ammo = 7
      float a = t.Aim(2.25, k)
      return a * 100 + (float)t.Left()
    }
    ";

    var vm = MakeVM(bhl, t => BhlNatives.EnableLazy(t, typeof(Game.Fleet.Ship)));
    double vm_res = Execute(vm, "test", Val.NewInt(2)).Stack.Pop().num;
    CommonChecks(vm);

    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "Gen", res.module.ns, BhlNatives.ManifestOf(ts));

    //NOTE: the narrowing is visible in the output, both on the call and on the field write
    Assert.Contains("v_t.Aim((float)(", src);
    Assert.Contains("v_t.angle = (float)(", src);
    Assert.Contains("v_t.ammo = (int)(", src);

    var gen = TestCLREmitter.CompileCs(src).GetType("Gen");
    gen.GetMethod("__BindNatives").Invoke(null, new object[] { ts });
    double cs_res = Convert.ToDouble(gen.GetMethod("test").Invoke(null, new object[] { 2L }));

    Assert.Equal(1280, vm_res);
    Assert.Equal(vm_res, cs_res);
  }

  //NOTE: native symbols are addressed by position, so what the compiler discovered and what
  //      the runtime registers have to be the same list in the same order
  [Fact]
  public void TestDiscoveryOrderFollowsTheScript()
  {
    string bhl = @"
    func float test() {
      Game.Fleet.Dock d = new Game.Fleet.Dock
      d.slots = 2
      Game.Fleet.Ship s = new Game.Fleet.Ship
      s.hull = 1
      return d.slots + s.hull
    }
    ";

    var a = new Types();
    BhlNatives.EnableLazy(a, typeof(Game.Fleet.Ship));
    Parse(bhl, a, throw_errors: true);

    var b = new Types();
    BhlNatives.EnableLazy(b, typeof(Game.Fleet.Ship));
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
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));

    Parse(@"
    func float test() {
      Game.Fleet.Ship s = new Game.Fleet.Ship
      return s.hull
    }
    ", ts, throw_errors: true);

    Assert.Equal(new[] { "Ship" }, BhlNatives.DiscoveredIn(ts).Select(t => t.Name).ToList());
  }

  [Fact]
  public void TestAnUnknownNameIsStillAnError()
  {
    var ts = new Types();
    BhlNatives.EnableLazy(ts, typeof(Game.Fleet.Ship));

    var res = Parse(@"
    func float test() {
      Game.Fleet.Submarine s = new Game.Fleet.Submarine
      return 0
    }
    ", ts).result;

    Assert.NotEmpty(res.errors);
  }
}
