using System;
using bhl;
using Xunit;

public class TestMethodPtr : BHL_TestBase
{
  [Fact]
  public void TestBoundMethodPtr()
  {
    string bhl = @"
    class Unit {
      int hp

      func void Hit(int dmg) {
        this.hp = this.hp - dmg
      }

      func int Left(int scale, int bonus = 5) {
        return this.hp * scale + bonus
      }
    }

    func int test() {
      Unit u = {hp: 100}
      Unit other = {hp: 1}

      func void(int) hit = u.Hit
      func int(int, int) left = u.Left

      //the object is captured, not the variable
      u = other

      hit(10)
      hit(20)
      return left(2, 3)
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(143, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMethodPtrOutlivesItsScopeAndIsPassedAround()
  {
    string bhl = @"
    class Counter {
      int n
      func int Inc() {
        this.n = this.n + 1
        return this.n
      }

      func func int() Me() {
        return this.Inc
      }
    }

    func func int() make() {
      Counter c = {}
      return c.Inc
    }

    func int twice(func int() fn) {
      fn()
      return fn()
    }

    func int test() {
      var a = make()
      var b = (new Counter).Me()
      return twice(a) * 10 + twice(b) + twice((new Counter).Inc) * 100
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(222, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMethodPtrDispatch()
  {
    string bhl = @"
    interface IShape {
      func int Area()
    }

    class Base : IShape {
      virtual func int Area() { return 1 }
      func int Plain() { return 7 }
    }

    class Sub : Base {
      override func int Area() { return 2 }
    }

    func int test() {
      Base b = new Sub
      IShape s = new Sub
      Sub sub = {}
      func int() virt = b.Area
      func int() iface = s.Area
      func int() inherited = sub.Plain
      return virt() * 100 + iface() * 10 + inherited()
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(227, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMethodPtrMultiReturnAndVariadic()
  {
    string bhl = @"
    class Foo {
      int k
      func int,string Pair(int a) { return a * this.k, ""x"" }
      func int Sum(...[]int xs) {
        int s = this.k
        foreach(var x in xs) { s += x }
        return s
      }
    }

    func int test() {
      Foo f = {k: 3}
      func int,string(int) pair = f.Pair
      int n
      string s
      n, s = pair(5)
      var sum = f.Sum
      //as with any func pointer, variadic arguments are passed as an array
      return n * 100 + s.Count * 10 + sum([1, 2])
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(1516, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCoroMethodPtr()
  {
    string bhl = @"
    class Foo {
      int k
      coro func int Wait() {
        yield()
        return this.k
      }
    }

    coro func int test() {
      Foo f = {k: 9}
      coro func int() w = f.Wait
      return yield w()
    }
    ";

    var vm = MakeVM(bhl);
    var fb = vm.Start("test");
    Assert.True(vm.Tick());
    Assert.False(vm.Tick());
    Assert.Equal(9, fb.Stack.Pop().num);
    CommonChecks(vm);
  }

  static void BindNFoo(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "NFoo",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new object(), type); }
    );
    cl.Define(new FuncSymbolNative(new Origin(), "Twice", ts.T("int"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var v = exec.stack.PopRelease().num;
        exec.stack.PopRelease();
        exec.stack.Push(Val.NewInt(v * 2));
        return null;
      },
      new FuncArgSymbol("v", ts.T("int"))
    ));
    cl.Define(new FuncSymbolNative(new Origin(), "Twice", ts.T("string"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var v = exec.stack.PopRelease().str;
        exec.stack.PopRelease();
        exec.stack.Push(Val.NewStr(v + v));
        return null;
      },
      new FuncArgSymbol("v", ts.T("string"))
    ));
    cl.Setup();
    ts.ns.Define(cl);
  }

  [Fact]
  public void TestNativeMethodPtrAndOverloadByExpectedType()
  {
    string bhl = @"
    func int len(func string(string) fn) {
      return fn(""abc"").Count
    }

    func int pick(int a) { return a }
    func int pick(string s) { return s.Count }

    func int test() {
      NFoo f = {}
      func int(int) num = f.Twice
      func string(string) str = f.Twice
      func int(string) free = pick
      return num(21) * 1000 + str(""ab"").Count * 100 + len(f.Twice) * 10 + free(""xyz"")
    }
    ";

    var vm = MakeVM(bhl, BindNFoo);
    Assert.Equal(42463, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMethodPtrsInLoopLambdaAndParal()
  {
    string bhl = @"
    class C {
      int n
      func int Add(int v) {
        this.n = this.n + v
        return this.n
      }
    }

    coro func int test() {
      []func int(int) ps = []
      for(int i = 0; i < 3; i++) {
        C c = {n: i * 10}
        ps.Add(c.Add)
      }
      int res = ps[0](1) + ps[1](1) + ps[2](1)

      C shared = {}
      func int() l = func int() {
        func int(int) a = shared.Add
        return a(5)
      }
      res = res + l() * 100

      paral {
        {
          var p = shared.Add
          p(1)
          yield()
        }
        {
          var q = shared.Add
          q(2)
        }
      }
      return res + shared.n * 1000
    }
    ";

    var vm = MakeVM(bhl);
    var fb = vm.Start("test");
    while(vm.Tick()) {}
    Assert.Equal(33 + 500 + 8000, fb.Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMethodPtrErrors()
  {
    AssertError<Exception>(delegate() { Compile(@"
    class Foo { func void Set(ref int a) { a = 1 } }
    func test() {
      Foo f = {}
      var p = f.Set
    }"); }, "pointers to methods with 'ref' arguments are not supported");

    AssertError<Exception>(delegate() { Compile(@"
    class Foo { func void Bar() { } }
    func test() {
      Foo f = {}
      func int() p = f.Bar
    }"); }, "incompatible types");

    AssertError<Exception>(delegate() { Compile(@"
    class Foo { func void Bar() { } }
    func test() {
      Foo f = {}
      f.Bar = null
    }"); }, "invalid assignment");

    AssertError<Exception>(delegate() { Compile(@"
    class Foo { func void Bar() { } }
    Foo g = {}
    func() p = g.Bar
    "); }, "method pointers are only allowed inside functions");
  }
}
