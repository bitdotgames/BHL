using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class TestCtor : BHL_TestBase
{
  [Fact]
  public void TestCtorWithArgs()
  {
    string bhl = @"
    class Unit {
      int hp
      string name

      func Unit(string name, int hp = 100) {
        this.name = name
        this.hp = hp
      }
    }

    func int test() {
      var a = new Unit(""orc"")
      var b = new Unit(hp: 7, name: ""rat"")
      return a.hp + b.hp + a.name.Count + b.name.Count
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(113, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCtorOverloadsAndEarlyReturn()
  {
    string bhl = @"
    class Conf {
      int hp
    }

    class Unit {
      int hp

      func Unit(int hp) {
        if(hp < 0) {
          return
        }
        this.hp = hp
      }

      func Unit(Conf c) {
        this.hp = c.hp * 2
      }
    }

    func int test() {
      Conf c = {hp: 10}
      return (new Unit(3)).hp + (new Unit(c)).hp + (new Unit(-5)).hp
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(23, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCtorWithoutArgsRunsForNewAndJson()
  {
    string bhl = @"
    class Unit {
      int hp
      int armor

      func Unit() {
        this.hp = 100
      }
    }

    class Squad {
      Unit leader
      []Unit units
    }

    func int test() {
      var a = new Unit
      var b = new Unit()
      Unit c = {armor: 1}
      var d = new Unit {hp: 5}
      Squad s = {leader: {armor: 2}, units: [{}, {hp: 1}]}
      return a.hp + b.hp + c.hp + c.armor + d.hp + s.leader.hp + s.leader.armor + s.units[0].hp + s.units[1].hp
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(100 + 100 + 101 + 5 + 102 + 100 + 1, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCtorThenJson()
  {
    string bhl = @"
    class Unit {
      int hp
      string name

      func Unit(int hp) {
        this.hp = hp
        this.name = ""none""
      }
    }

    func string test() {
      var u = new Unit(10) {name: ""boss""}
      return u.name + (string)u.hp
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal("boss10", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestBaseCtors()
  {
    string bhl = @"
    class Base {
      string log

      func Base() {
        this.log = ""B""
      }

      func Base(string s) {
        this.log = s
      }
    }

    class Implicit : Base {
      func Implicit() {
        this.log = this.log + ""I""
      }
    }

    class Explicit : Base {
      func Explicit(string s) {
        base(s + ""!"")
        this.log = this.log + ""E""
      }
    }

    class NoCtor : Base {
      int extra
    }

    class Deep : NoCtor {
      func Deep() {
        this.log = this.log + ""D""
      }
    }

    func string test() {
      return (new Implicit).log + "","" + (new Explicit(""x"")).log + "","" +
             (new NoCtor).log + "","" + (new NoCtor(""n"")).log + "","" + (new Deep).log
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal("BI,x!E,B,n,BD", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestClassNameIsStillATypeInsideTheClass()
  {
    string bhl = @"
    class Node {
      Node next
      int v

      func Node(int v) {
        this.v = v
      }

      func Node Push(int v) {
        Node n = new Node(v)
        n.next = this
        return n
      }
    }

    func int test() {
      var n = (new Node(1)).Push(2)
      return n.v * 10 + n.next.v
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(21, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestCtorsFromAnotherLoadedModule()
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("a.bhl", @"
    class Base {
      int v
      func Base() { this.v = 1 }
      func Base(int v) { this.v = v }
    }", ref files);
    NewTestFile("b.bhl", @"
    import ""a""
    class Sub : Base {
      func Sub(int v) {
        base(v * 2)
        this.v = this.v + 1
      }
    }
    func int test() {
      return (new Sub(10)).v + (new Base).v + (new Base(5)).v
    }", ref files);

    var ts = new Types();
    var vm = new VM(ts, new ModuleLoader(ts, await CompileFiles(MakeCompileConf(files))));
    vm.LoadModule("b");
    Assert.Equal(27, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  class Color
  {
    public double r, g;
  }

  static void BindColor(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Color",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new Color(), type); }
    );
    cl.Define(new FieldSymbol(new Origin(), "r", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld) { v.SetFlt(((Color)ctx.obj).r); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld) { ((Color)ctx.obj).r = v.num; }
    ));
    cl.Define(new FieldSymbol(new Origin(), "g", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld) { v.SetFlt(((Color)ctx.obj).g); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld) { ((Color)ctx.obj).g = v.num; }
    ));
    cl.DefineCtor(
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var g = exec.stack.PopRelease().num;
        var r = exec.stack.PopRelease().num;
        var self = (Color)exec.stack.Peek().obj;
        self.r = r;
        self.g = g;
        return null;
      },
      new FuncArgSymbol("r", ts.T("float")),
      new FuncArgSymbol("g", ts.T("float"))
    );
    cl.DefineCtor(
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var gray = exec.stack.PopRelease().num;
        ((Color)exec.stack.Peek().obj).r = gray * 10;
        return null;
      },
      new FuncArgSymbol("gray", ts.T("int"))
    );
    cl.Setup();
    ts.ns.Define(cl);
  }

  [Fact]
  public void TestNativeCtors()
  {
    string bhl = @"
    func float test() {
      var a = new Color(1, 2)
      var b = new Color(3)
      var c = new Color(g: 5, r: 4) {r: 100}
      return a.r + a.g + b.r + c.r + c.g
    }
    ";

    var vm = MakeVM(bhl, BindColor);
    Assert.Equal(1 + 2 + 30 + 100 + 5, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);

    AssertError<Exception>(delegate() { Compile("func test() { var c = new Color }", BindColor); },
      "type 'Color' has no constructor without arguments");
  }

  void Bad(string body, string msg)
  {
    AssertError<Exception>(delegate() { Compile(body); }, msg);
  }

  [Fact]
  public void TestCtorErrors()
  {
    const string unit = @"
    class Unit {
      int hp
      func Unit(int hp) { this.hp = hp }
    }
    ";

    Bad(unit + "func test() { var u = new Unit }", "type 'Unit' has no constructor without arguments");
    Bad(unit + "func test() { Unit u = {hp: 1} }", "type 'Unit' has no constructor without arguments");
    Bad(unit + "func test() { var u = new Unit(\"a\") }", "incompatible types");
    Bad(unit + "class Sub : Unit { func Sub() { } }", "base class has no constructor without arguments, call one with base(..)");
    const string b = "class B { int hp\n func B() { } func B(int hp) { } } ";
    Bad(b + "class Sub : B { func Sub() { this.hp = 1\n base(1) } }", "base(..) is only allowed as the first statement of a constructor");
    Bad(b + "class Sub : B { func foo() { base(1) } }", "base(..) is only allowed as the first statement of a constructor");
    Bad("class Foo { } class Sub : Foo { func Sub() { base() } }", "base class has no constructor");
    Bad("class Foo { } func test() { var f = new Foo(1) }", "type 'Foo' has no constructor");
    Bad("class Foo { static func Foo() { } }", "constructor can't have attributes");
    Bad("class Foo { func int Foo() { return 1 } }", "constructor can't have a return type, and a method can't be named like its class");
    Bad("class Foo { func void Foo() { } }", "constructor can't have a return type, and a method can't be named like its class");
    Bad("class Foo { func Foo() { return 1 } }", "constructor can't return a value");
    Bad("class Foo { func Foo(int a) { } func Foo(int b) { } }", "already defined symbol");
  }

  [Fact]
  public void TestVariadicCtor()
  {
    string bhl = @"
    class V {
      int n
      func V(...[]int xs) { this.n = xs.Count + 5 }
    }

    func int test() {
      V j = {}
      return (new V(1, 2, 3)).n * 100 + (new V).n * 10 + j.n
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(855, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestClassWithoutCtorAcceptsEmptyParens()
  {
    string bhl = @"
    class Foo {
      int a
    }

    func int test() {
      var f = new Foo() {a: 4}
      return f.a
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(4, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }
}
