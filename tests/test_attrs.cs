using System;
using System.Collections.Generic;
using System.IO;
using bhl;
using Xunit;

public class TestAttrs : BHL_TestBase
{
  static void BindAttrs(Types ts)
  {
    var en = new EnumSymbolScript(new Origin(), "Mode");
    ts.ns.Define(en);
    en.Define(new EnumItemSymbol(new Origin(), "Fast", 7));

    ts.ns.Define(new AttrSymbol(new Origin(), "export"));
    ts.ns.Define(new AttrSymbol(new Origin(), "range", ts.T("float"), ts.T("float")));
    ts.ns.Define(new AttrSymbol(new Origin(), "rpc", ts.T("string")));
    ts.ns.Define(new AttrSymbol(new Origin(), "mode", ts.T("Mode")));

    var ui = ts.ns.Nest("ui");
    ui.Define(new AttrSymbol(new Origin(), "hint", ts.T("string"), ts.T("bool")));
  }

  //what a runtime sees: the module after it went through the binary format
  ModuleDeclared Reload(string bhl)
  {
    var ms = new MemoryStream();
    Compile(bhl, BindAttrs).ToStream(ms);

    var ts = new Types();
    BindAttrs(ts);
    return ModuleDeclared.FromStream(ts, new MemoryStream(ms.ToArray()));
  }

  static string Dump(Symbol s)
  {
    if(s.attrs == null)
      return "";

    var items = new List<string>();
    foreach(var a in s.attrs)
    {
      var args = new List<string>();
      foreach(var arg in a.args)
        args.Add(arg.type == ConstType.STR ? "'" + arg.str + "'" : arg.type + ":" + arg.num.ToString(System.Globalization.CultureInfo.InvariantCulture));
      items.Add(a.name + "(" + string.Join(",", args) + ")");
    }
    return string.Join(" ", items);
  }

  [Fact]
  public void TestAllTargetsSurviveBinaryFormat()
  {
    string bhl = @"
    @export
    int gvar

    @mode(Mode.Fast)
    enum Kind { A = 1 }

    @rpc(""iface"")
    interface IFoo {
      @rpc(""imethod"")
      func int bar()
    }

    namespace game {
      @export @ui.hint(""tip"", true)
      class Unit {
        @range(-1, 2.5)
        float hp

        @rpc(""hit"")
        coro func Hit() { yield() }

        func NoAttrs() {}
      }
    }

    @rpc(""free"")
    func test() {}
    ";

    var m = Reload(bhl);

    Assert.Equal("export()", Dump(m.ns.Resolve("gvar")));
    Assert.Equal("mode(INT:7)", Dump(m.ns.Resolve("Kind")));
    Assert.Equal("rpc('free')", Dump(m.ns.Resolve("test")));

    var ifoo = (InterfaceSymbol)m.ns.Resolve("IFoo");
    Assert.Equal("rpc('iface')", Dump(ifoo));
    Assert.Equal("rpc('imethod')", Dump(ifoo.Resolve("bar")));

    var unit = (ClassSymbol)m.ns.ResolveSymbolByPath("game.Unit");
    Assert.Equal("export() ui.hint('tip',BOOL:1)", Dump(unit));
    Assert.Equal("range(INT:-1,FLT:2.5)", Dump(unit.Resolve("hp")));
    Assert.Equal("rpc('hit')", Dump(unit.Resolve("Hit")));
    Assert.Null(unit.Resolve("NoAttrs").attrs);
  }

  [Fact]
  public void TestEachOverloadKeepsItsOwn()
  {
    string bhl = @"
    @rpc(""int"")
    func foo(int a) {}

    func foo(string a) {}

    @rpc(""float"")
    func foo(float a) {}
    ";

    var all = Reload(bhl).ns.ResolveAll("foo");

    Assert.Equal(3, all.Count);
    Assert.Equal("rpc('int')", Dump(all[0]));
    Assert.Equal("", Dump(all[1]));
    Assert.Equal("rpc('float')", Dump(all[2]));
  }

  [Fact]
  public void TestModuleWithAttrsRuns()
  {
    string bhl = @"
    @rpc(""x"")
    func int test() { return 10 }
    ";

    var vm = MakeVM(bhl, BindAttrs);
    Assert.Equal(10, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestNoAttrsAddNothingToBinary()
  {
    string bhl = @"
    func test() {}
    ";

    var plain = new MemoryStream();
    Compile(bhl, BindAttrs).ToStream(plain, leave_open: true);

    var with_attr = new MemoryStream();
    Compile("@export" + bhl, BindAttrs).ToStream(with_attr, leave_open: true);

    //the attributed one only grows at the tail, the rest is what an old reader expects
    Assert.True(with_attr.Length > plain.Length);
    Assert.Equal(plain.ToArray(), with_attr.ToArray().AsSpan(0, (int)plain.Length).ToArray());
  }

  [Fact]
  public void TestUnknownAttr()
  {
    string bhl = @"
    @nope
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "attribute 'nope' not found",
      new PlaceAssert(bhl, @"
    @nope
-----^"
      )
    );
  }

  [Fact]
  public void TestWrongArgsNum()
  {
    string bhl = @"
    @range(1)
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "attribute 'range' expects 2 argument(s)",
      new PlaceAssert(bhl, @"
    @range(1)
-----^"
      )
    );
  }

  [Fact]
  public void TestWrongArgType()
  {
    string bhl = @"
    @rpc(10)
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "incompatible types: 'string' and 'int'",
      new PlaceAssert(bhl, @"
    @rpc(10)
---------^"
      )
    );
  }

  [Fact]
  public void TestArgMustBeConst()
  {
    string bhl = @"
    string name = ""x""

    @rpc(name)
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "attribute argument must be a constant",
      new PlaceAssert(bhl, @"
    @rpc(name)
---------^"
      )
    );
  }
}
