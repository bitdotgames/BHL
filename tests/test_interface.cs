using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class TestInterface : BHL_TestBase
{
  [Fact]
  public void TestEmptyUserInterface()
  {
    {
      string bhl = @"
      interface Foo {}
      ";

      var vm = MakeVM(bhl);
      var symb = vm.ResolveNamedByPath("Foo") as InterfaceSymbolScript;
      Assert.True(symb != null);
    }

    {
      string bhl = @"
      interface Foo { }
      ";

      var vm = MakeVM(bhl);
      var symb = vm.ResolveNamedByPath("Foo") as InterfaceSymbolScript;
      Assert.True(symb != null);
    }

    {
      string bhl = @"
      interface Foo {
      }
      ";

      var vm = MakeVM(bhl);
      var symb = vm.ResolveNamedByPath("Foo") as InterfaceSymbolScript;
      Assert.True(symb != null);
    }
  }

  [Fact]
  public void TestUserInterfaceWithMethod()
  {
    string bhl = @"
    interface Foo {
      func hey(int a, float b)
    }
    ";

    var vm = MakeVM(bhl);
    var symb = vm.ResolveNamedByPath("Foo") as InterfaceSymbolScript;
    Assert.True(symb != null);
    var hey = symb.FindMethod("hey").signature;
    Assert.True(hey != null);
    Assert.Equal(2, hey.arg_types.Count);
    Assert.Equal(Types.Int, hey.arg_types[0].Get());
    Assert.Equal(Types.Float, hey.arg_types[1].Get());
    Assert.Equal(Types.Void, hey.return_type.Get());
  }

  [Fact]
  public void TestUserInterfaceWithSeveralMethods()
  {
    string bhl = @"
    class Bar {
    }

    interface Foo {
      func bool hey(int a, float b)
      func Bar,int bar(string s)
    }
    ";

    var vm = MakeVM(bhl);
    var symb = vm.ResolveNamedByPath("Foo") as InterfaceSymbolScript;
    Assert.True(symb != null);

    var hey = symb.FindMethod("hey").signature;
    Assert.True(hey != null);
    Assert.Equal(2, hey.arg_types.Count);
    Assert.Equal(Types.Int, hey.arg_types[0].Get());
    Assert.Equal(Types.Float, hey.arg_types[1].Get());
    Assert.Equal(Types.Bool, hey.return_type.Get());

    var bar = symb.FindMethod("bar").signature;
    Assert.True(bar != null);
    Assert.Single(bar.arg_types);
    Assert.Equal(Types.String, bar.arg_types[0].Get());
    var tuple = (TupleType)bar.return_type.Get();
    Assert.Equal(2, tuple.Count);
    AssertEqual("Bar", tuple[0].ToString());
    Assert.Equal(Types.Int, tuple[1].Get());
  }

  [Fact]
  public void TestUserInterfaceInheritanceIrrelevantOrder()
  {
    string bhl = @"
    interface Foo : Wow {
      func bool hey(int a, float b)
    }

    interface Wow
    {
      func Bar,int bar(string s)
    }

    class Bar {
    }

    ";

    var vm = MakeVM(bhl);
    {
      var symb = vm.ResolveNamedByPath("Foo") as InterfaceSymbolScript;
      Assert.True(symb != null);
      Assert.Equal(1, symb.inherits.Count);
      AssertEqual("Wow", symb.inherits[0].name);
      Assert.Single(symb);

      var hey = symb.FindMethod("hey").signature;
      Assert.True(hey != null);
      Assert.Equal(2, hey.arg_types.Count);
      Assert.Equal(Types.Int, hey.arg_types[0].Get());
      Assert.Equal(Types.Float, hey.arg_types[1].Get());
      Assert.Equal(Types.Bool, hey.return_type.Get());

      var bar = symb.FindMethod("bar").signature;
      Assert.True(bar != null);
      Assert.Single(bar.arg_types);
      Assert.Equal(Types.String, bar.arg_types[0].Get());
      var tuple = (TupleType)bar.return_type.Get();
      Assert.Equal(2, tuple.Count);
      AssertEqual("Bar", tuple[0].ToString());
      Assert.Equal(Types.Int, tuple[1].Get());
    }

    {
      var symb = vm.ResolveNamedByPath("Wow") as InterfaceSymbolScript;
      Assert.True(symb != null);
      Assert.Equal(0, symb.inherits.Count);
      Assert.Single(symb);

      var bar = symb.FindMethod("bar").signature;
      Assert.True(bar != null);
      Assert.Single(bar.arg_types);
      Assert.Equal(Types.String, bar.arg_types[0].Get());
      var tuple = (TupleType)bar.return_type.Get();
      Assert.Equal(2, tuple.Count);
      AssertEqual("Bar", tuple[0].ToString());
      Assert.Equal(Types.Int, tuple[1].Get());
    }
  }

  [Fact]
  public void TestUserInterfaceDeepInheritance()
  {
    string bhl = @"
    interface A_sub : A {
      func int a_sub()
    }

    interface AB : A, B_sub, A_sub {
      func int ab()
    }

    class Imp : AB, B_sub {
      func int a() {
        return 4
      }
      func int b() {
        return 3
      }
      func int a_sub() {
        return 40
      }
      func int b_sub() {
        return 30
      }
      func int ab() {
        return this.a() + this.b() + this.a_sub() + this.b_sub()
      }
    }

    interface A {
      func int a()
    }

    interface B_sub : B {
      func int b_sub()
    }

    interface B {
      func int b()
    }

    func int test() {
      Imp imp = {}
      return imp.ab()
    }

    ";

    var vm = MakeVM(bhl);
    Assert.Equal(4 + 3 + 40 + 30, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestUserInterfaceMethodDefaultValuesNotAllowed()
  {
    string bhl = @"
    interface Foo {
      func hey(int a, float b = 1)
    }
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl); },
      "default argument value is not allowed",
      new PlaceAssert(bhl, @"
      func hey(int a, float b = 1)
----------------------^"
      )
    );
  }

  [Fact]
  public void TestClassDoesntImplementInterface()
  {
    {
      string bhl = @"
      interface IFoo {
        func int bar(int i)
      }
      class Foo : IFoo {
      }
      ";
      AssertError<Exception>(
        delegate() { Compile(bhl); },
        "class 'Foo' doesn't implement interface 'IFoo' method 'func int bar(int i)'",
        new PlaceAssert(bhl, @"
      class Foo : IFoo {
------^"
        )
      );
    }

    {
      string bhl = @"
      interface IFoo {
        func int bar(int i)
      }
      class Foo : IFoo {
        func bar(int i) { }
      }
      ";
      AssertError<Exception>(
        delegate() { Compile(bhl); },
        "class 'Foo' doesn't implement interface 'IFoo' method 'func int bar(int i)'",
        new PlaceAssert(bhl, @"
      class Foo : IFoo {
------^"
        )
      );
    }

    {
      string bhl = @"
      interface IFoo {
        func int,string bar(int i)
      }
      class Foo : IFoo {
        func int,int bar(int i) {
          return 1,2
        }
      }
      ";
      AssertError<Exception>(
        delegate() { Compile(bhl); },
        "class 'Foo' doesn't implement interface 'IFoo' method 'func int,string bar(int i)'",
        new PlaceAssert(bhl, @"
      class Foo : IFoo {
------^"
        )
      );
    }

    {
      string bhl = @"
      interface IFoo {
        func int,string bar(int i)
      }

      class Foo {
      }

      func foo(IFoo ifoo) {
      }

      func test() {
        Foo f = {}
        foo(f)
      }
      ";
      AssertError<Exception>(
        delegate() { Compile(bhl); },
        "incompatible types: 'IFoo' and 'Foo'",
        new PlaceAssert(bhl, @"
        foo(f)
------------^"
        )
      );
    }
  }

  [Fact]
  public void TestDoubleImplementationIsNotAllowed()
  {
    string bhl = @"
    interface IFoo {
      func foo()
    }

    interface IBar {
      func bar()
    }

    class Foo : IFoo, IBar, IFoo {
    }
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl); },
      "interface is implemented already",
      new PlaceAssert(bhl, @"
    class Foo : IFoo, IBar, IFoo {
----------------------------^"
      )
    );
  }

  [Fact]
  public void TestDoubleInheritanceIsNotAllowed()
  {
    string bhl = @"
    interface IFoo {
      func foo()
    }

    interface IBar : IFoo, IFoo {
      func bar()
    }
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl); },
      "interface is inherited already",
      new PlaceAssert(bhl, @"
    interface IBar : IFoo, IFoo {
---------------------------^"
      )
    );
  }

  [Fact]
  public void TestSelfInheritanceIsNotAllowed()
  {
    string bhl = @"
    interface IFoo {
      func foo()
    }

    interface IBar : IBar {
      func bar()
    }
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl); },
      "self inheritance is not allowed",
      new PlaceAssert(bhl, @"
    interface IBar : IBar {
---------------------^"
      )
    );
  }

  //NOTE: the class equivalent crashed the process while this one was silently accepted -
  //      both are rejected the same way now
  [Fact]
  public void TestIndirectInheritanceCycleIsNotAllowed()
  {
    string bhl = @"
    interface IFoo : IBar {
      func foo()
    }

    interface IBar : IFoo {
      func bar()
    }
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl); },
      "inheritance cycle is not allowed",
      new PlaceAssert(bhl, @"
    interface IBar : IFoo {
---------------------^"
      )
    );
  }

  [Fact]
  public void TestClassImplementsInterface()
  {
    {
      string bhl = @"
      interface IFoo {
        func int bar(int i)
      }
      class Foo : IFoo {
        func int bar(int i) {
          return i
        }
      }
      ";
      var vm = MakeVM(bhl);
      var symb = vm.ResolveNamedByPath("Foo") as ClassSymbol;
      Assert.True(symb != null);
      Assert.Equal(1, symb.implements.Count);
      AssertEqual("IFoo", symb.implements[0].GetName());
    }

    {
      string bhl = @"
      interface IFoo {
        func int,string bar(int i)
      }
      class Foo : IFoo {
        func int,string bar(int i) {
          return i,""foo""
        }
      }
      ";
      Compile(bhl);
    }
  }

  [Fact]
  public void TestCallInterfaceFuncAsVar()
  {
    {
      string bhl = @"
      interface IFoo {
        func int bar(int i)
      }
      class Foo : IFoo {
        func int bar(int i) {
          return i+1
        }
      }

      func int test() {
        Foo foo = {}
        IFoo ifoo = foo
        return ifoo.bar(42)
      }
      ";

      var c = Compile(bhl);

      var expected =
          new ModuleCompiler()
            .UseCode()
            .EmitChain(Opcodes.Frame, new int[] { 1 + 1 /*this*/, 1 })
            .EmitChain(Opcodes.GetVarScalar, new int[] { 1 })
            .EmitChain(Opcodes.Constant, new int[] { ConstIdx(c, 1) })
            .EmitChain(Opcodes.Add)
            .EmitChain(Opcodes.Return)
            .EmitChain(Opcodes.Frame, new int[] { 2, 1 })
            .EmitChain(Opcodes.New, new int[] { TypeIdx(c, c.ns.T("Foo")) })
            .EmitChain(Opcodes.SetVar, new int[] { 0 })
            .EmitChain(Opcodes.GetVar, new int[] { 0 })
            .EmitChain(Opcodes.SetVar, new int[] { 1 })
            .EmitChain(Opcodes.GetVar, new int[] { 1 })
            .EmitChain(Opcodes.Constant, new int[] { ConstIdx(c, 42) })
            .EmitChain(Opcodes.CallMethodIface, new int[] { 0, TypeIdx(c, c.ns.T("IFoo")), 1 })
            .EmitChain(Opcodes.Return)
        ;
      AssertEqual(c, expected);

      var vm = MakeVM(c);
      Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }

    {
      string bhl = @"
      interface IBarBase1 {
        func int bar1(int i)
      }
      interface IBarBase2 {
        func int bar2(int i)
      }
      interface IBar : IBarBase1, IBarBase2 {
        func foo()
      }
      class Foo : IBar {
        func foo() { }

        func int bar1(int i) {
          return i+1
        }

        func int bar2(int i) {
          return i-1
        }
      }

      func int test() {
        Foo foo = {}
        IBarBase2 ifoo = foo
        return ifoo.bar2(42)
      }
      ";
      var vm = MakeVM(bhl);
      Assert.Equal(41, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestCallInterfaceFuncAsVarOrderIrrelevant()
  {
    string bhl = @"
    func int test() {
      Foo foo = {}
      IBarBase2 ifoo = foo
      return ifoo.bar2(42)
    }

    interface IBar : IBarBase1, IBarBase2 {
      func foo()

      func Foo circularDependency()
    }
    class Foo : IBar {
      func foo() { }

      func int bar1(int i) {
        return i+1
      }

      func int bar2(int i) {
        return i-1
      }

      func Foo circularDependency() {
        return this
      }
    }

    interface IBarBase1 {
      func int bar1(int i)
    }
    interface IBarBase2 {
      func int bar2(int i)
    }
    ";
    var vm = MakeVM(bhl);
    Assert.Equal(41, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestPassInterfaceAsFuncArgAndCall()
  {
    {
      string bhl = @"
      interface IFoo {
        func int bar(int i)
      }
      class Foo : IFoo {
        func int bar(int i) {
          return i+1
        }
      }

      func int call(IFoo f, int i) {
        return f.bar(i)
      }

      func int test() {
        Foo f = {}
        return call(f, 42)
      }
      ";
      var vm = MakeVM(bhl);
      Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }

    {
      string bhl = @"
      interface IBarBase {
        func int bar(int i)
      }
      interface IBar : IBarBase {
        func foo()
      }
      class Foo : IBar {
        func foo() { }

        func int bar(int i) {
          return i+1
        }
      }

      func int call(IBarBase b, int i) {
        return b.bar(i)
      }

      func int test() {
        Foo f = {}
        return call(f, 42)
      }
      ";
      var vm = MakeVM(bhl);
      Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestPassInterfaceAsFuncArgAndCallOrderIrrelevant()
  {
    {
      string bhl = @"
      func int test() {
        Foo f = {}
        return call(f, 42)
      }
      class Foo : IBar {
        func foo() { }

        func int bar(int i) {
          return i+1
        }
      }

      interface IBar : IBarBase {
        func foo()
      }
      interface IBarBase {
        func int bar(int i)
      }
      func int call(IBarBase b, int i) {
        return b.bar(i)
      }

      ";
      var vm = MakeVM(bhl);
      Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestNullInterface()
  {
    string bhl = @"
    interface IFoo {
      func int foo()
    }

    func bool test() {
      IFoo ifoo = null
      return ifoo == null
    }
    ";
    var vm = MakeVM(bhl);
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptInterfaceDeclaredFromBindings()
  {
    string bhl = @"
    class Foo : IFoo {
      func int bar(int i) {
        return i+1
      }
    }

    func int test() {
      IFoo ifoo = new Foo
      return ifoo.bar(41)
    }
    ";
    var ts_fn = new Action<Types>((ts) =>
    {
      var ifs = new InterfaceSymbolScript(new Origin(), "IFoo");
      ifs.DefineMethod("bar", ts.T("int"), new FuncArgSymbol("i", ts.T("int")));
      ts.ns.Define(ifs);
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptInterfaceDeclaredFromBindingsNoArgsMultiArgsAndCoro()
  {
    string bhl = @"
    class Foo : IFoo {
      func hey() {
      }

      func int sum(int a, int b, int c) {
        return a + b + c
      }

      coro func int Doer() {
        yield()
        return 42
      }
    }

    coro func int test() {
      IFoo ifoo = new Foo
      ifoo.hey()
      int s = ifoo.sum(1, 2, 3)
      return s + yield ifoo.Doer()
    }
    ";
    var ts_fn = new Action<Types>((ts) =>
    {
      var ifs = new InterfaceSymbolScript(new Origin(), "IFoo");
      ifs.DefineMethod("hey", Types.Void);
      ifs.DefineMethod("sum", ts.T("int"),
        new FuncArgSymbol("a", ts.T("int")),
        new FuncArgSymbol("b", ts.T("int")),
        new FuncArgSymbol("c", ts.T("int"))
      );
      ifs.DefineMethod("Doer", ts.T("int"), is_coro: true);
      ts.ns.Define(ifs);
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(6 + 42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptInterfaceDeclaredFromBindingsInheritance()
  {
    string bhl = @"
    class Foo : IBar {
      func int a() {
        return 4
      }
      func int b() {
        return 3
      }
    }

    func int test() {
      IBar ibar = new Foo
      return ibar.a() + ibar.b()
    }
    ";
    var ts_fn = new Action<Types>((ts) =>
    {
      var ia = new InterfaceSymbolScript(new Origin(), "IA");
      ia.DefineMethod("a", ts.T("int"));
      ts.ns.Define(ia);

      var ibar = new InterfaceSymbolScript(new Origin(), "IBar");
      ibar.SetInherits(new List<InterfaceSymbol> { ia });
      ibar.DefineMethod("b", ts.T("int"));
      ts.ns.Define(ibar);
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(7, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptInterfaceDeclaredFromBhlBindings()
  {
    string bindings_bhl = @"
    import "":std:symbols""

    func RegisterBindings(std.symbols.Types types) {
      var ifs = std.symbols.NewInterfaceSymbolScript(""IFoo"")
      ifs.DefineMethod(""bar"", types.T(""int""), [std.symbols.NewFuncArgSymbol(""i"", types.T(""int""))])
      types.ns.Define(ifs)
    }
    ";

    string bhl = @"
    class Foo : IFoo {
      func int bar(int i) {
        return i+1
      }
    }

    func int test() {
      IFoo ifoo = new Foo
      return ifoo.bar(41)
    }
    ";

    var ts_fn = new Action<Types>((ts) =>
    {
      var bind_vm = MakeVM(bindings_bhl);
      bind_vm.Execute("RegisterBindings", Val.NewObj(ts, std.symbols.TypesSymbol));
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestNonNullInterface()
  {
    string bhl = @"
    interface IFoo {
      func int foo()
    }

    class Foo : IFoo {
      func int foo() {
        return 42
      }
    }

    func bool test() {
      IFoo ifoo = new Foo
      return ifoo != null
    }
    ";
    var vm = MakeVM(bhl);
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Fact]
  public void TestImplementingNativeInterfaceNotSupported()
  {
    string bhl = @"
    class Foo : IFoo {
      func int bar(int i) {
        return i+1
      }
    }
    ";
    var ts_fn = new Action<Types>((ts) =>
    {
      var ifs = new InterfaceSymbolNative(
        new Origin(),
        "IFoo",
        null,
        new FuncSymbolNative(new Origin(), "bar", ts.T("int"), null,
          new FuncArgSymbol("int", ts.T("int"))
        )
      );
      ts.ns.Define(ifs);
    });

    AssertError<Exception>(
      delegate() { Compile(bhl, ts_fn); },
      "implementing native interfaces is not supported",
      new PlaceAssert(bhl, @"
    class Foo : IFoo {
----------------^"
      )
    );
  }

  [Fact]
  public void TestMixNativeAndScriptInterfacesNotSupported()
  {
    string bhl = @"
    interface IFoo {
      func int foo(int k)
    }
    class Foo : IBar, IFoo {
      func int foo(int k)
      {
        return k
      }

      func int bar(int i) {
        return i+1
      }
    }
    ";

    var ts_fn = new Action<Types>((ts) =>
    {
      var ifs = new InterfaceSymbolNative(
        new Origin(),
        "IBar",
        null,
        new FuncSymbolNative(new Origin(), "bar", ts.T("int"), null,
          new FuncArgSymbol("int", ts.T("int"))
        )
      );
      ts.ns.Define(ifs);
    });

    AssertError<Exception>(
      delegate() { Compile(bhl, ts_fn); },
      "implementing native interfaces is not supported",
      new PlaceAssert(bhl, @"
    class Foo : IBar, IFoo {
----------------^"
      )
    );
  }

  public interface IFooLocal
  {
  }

  public class LocalFoo : IFooLocal
  {
    public int X()
    {
      return 10;
    }

    public int Y()
    {
      return 20;
    }
  }

  [Fact]
  public void TestNativeInterfaceCastToConcreteType()
  {
    string bhl = @"
    func int test() {
      IFoo ifoo = create()
      Foo foo = (Foo)ifoo
      return foo.Y()
    }
    ";

    var ts_fn = new Action<Types>((ts) =>
    {
      {
        var fn = new FuncSymbolNative(new Origin(), "create", ts.T("IFoo"),
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            var foo = new LocalFoo();
            var v = Val.NewObj(foo, ts.T("IFoo").Get()); //NOTE: we set IFoo type
            exec.stack.Push(v);
            return null;
          }
        );

        ts.ns.Define(fn);
      }

      {
        var ifs = new InterfaceSymbolNative(
          new Origin(),
          "IFoo",
          null,
          typeof(IFooLocal)
        );
        ts.ns.Define(ifs);
        ifs.Setup();
      }

      {
        var cl = new ClassSymbolNative(new Origin(), "Foo", new List<ProxyType>() { ts.T("IFoo") },
          delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new LocalFoo(), type); },
          typeof(LocalFoo)
        );
        ts.ns.Define(cl);

        {
          var m = new FuncSymbolNative(new Origin(), "X", ts.T("int"),
            (VM.ExecState exec, FuncArgsInfo args_info) =>
            {
              var foo = (LocalFoo)exec.stack.Pop().obj;
              exec.stack.Push(foo.X());
              return null;
            }
          );
          cl.Define(m);
        }

        {
          var m = new FuncSymbolNative(new Origin(), "Y", ts.T("int"),
            (VM.ExecState exec, FuncArgsInfo args_info) =>
            {
              var foo = (LocalFoo)exec.stack.Pop().obj;
              exec.stack.Push(foo.Y());
              return null;
            }
          );
          cl.Define(m);
        }

        cl.Setup();
      }
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(20, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestCallImportedMethodFromLocalMethod()
  {
    string bhl1 = @"
    interface IFoo {
      func int a()
    }
    class A : IFoo {
      func int a() {
        return 10
      }
    }
    ";

    string bhl2 = @"
    import ""bhl1""

    func int test() {
      IFoo foo = new A
      return foo.a()
    }
    ";

    var vm = await MakeVM(new Dictionary<string, string>()
      {
        {"bhl1.bhl", bhl1},
        {"bhl2.bhl", bhl2}
      }
    );

    vm.LoadModule("bhl2");
    Assert.Equal(10, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestBugPassThisAsInterfaceArgToFreeFunc()
  {
    string bhl1 = @"
    import ""bhl2""
    namespace a {
      namespace c {
        interface IKlass {
          func Test()
        }
      }
      namespace b {
        func Foo(a.c.IKlass v) {
        }
      }
    }
    ";

    string bhl2 = @"
    import ""bhl1""
    namespace a {
      namespace c {
        class Klass : IKlass {
          func Test() {
            a.b.Foo(this)
          }
        }
      }
    }
    ";

    var vm = await MakeVM(new Dictionary<string, string>()
      {
        {"bhl1.bhl", bhl1},
        {"bhl2.bhl", bhl2}
      }
    );

    vm.LoadModule("bhl2");
    CommonChecks(vm);
  }

  public interface INativeFoo
  {
    int foo(int n);
  }

  public class NativeFoo : INativeFoo
  {
    public int foo(int n)
    {
      return n;
    }
  }

  [Fact]
  public void TestNativeClassAndInterface()
  {
    string bhl = @"
    func int test() {
      NativeFoo foo = {}
      INativeFoo ifoo = foo
      return ifoo.foo(42)
    }
    ";

    var ts_fn = new Action<Types>((ts) =>
    {
      var ifs = new InterfaceSymbolNative(
        new Origin(),
        "INativeFoo",
        null,
        new FuncSymbolNative(new Origin(), "foo", ts.T("int"),
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            int n = exec.stack.Pop();
            var f = (INativeFoo)exec.stack.Pop().obj;
            exec.stack.Push(f.foo(n));
            return null;
          },
          new FuncArgSymbol("int", ts.T("int"))
        )
      );
      ts.ns.Define(ifs);
      ifs.Setup();

      var cl = new ClassSymbolNative(new Origin(), "NativeFoo", new List<ProxyType>() { ts.T("INativeFoo") },
        delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new NativeFoo(), type); }
      );
      ts.ns.Define(cl);

      var m = new FuncSymbolNative(new Origin(), "foo", ts.T("int"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          int n = exec.stack.Pop();
          var f = (NativeFoo)exec.stack.Pop().obj;
          exec.stack.Push(f.foo(n));
          return null;
        },
        new FuncArgSymbol("int", ts.T("int"))
      );
      cl.Define(m);
      cl.Setup();
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestCircularDependencyInModules()
  {
    string bhl1 = @"
    import ""bhl2""
    namespace a {
      namespace b {
        func Foo(a.c.IKlass v) {
        }
      }
    }
    ";

    string bhl2 = @"
    import ""bhl1""
    namespace a {
      namespace c {
        interface IKlass {
          func Test()
        }
        class Klass : IKlass {
          func Test() {
            a.b.Foo(this)
          }
        }
      }
    }
    ";

    var vm = await MakeVM(new Dictionary<string, string>()
      {
        {"bhl1.bhl", bhl1},
        {"bhl2.bhl", bhl2}
      }
    );

    vm.LoadModule("bhl2");
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallByInterfaceOfAClassFarAbove()
  {
    string bhl = @"
    interface IBase { func int base() }
    interface I : IBase { func int get() }
    class A : I {
      func int base() { return 100 }
      virtual func int get() { return 1 }
    }
    class B : A { }
    class C : B {
      override func int get() { return 3 }
    }

    func int call(I i) { return i.get() + i.base() }
    func int call_base(IBase i) { return i.base() }

    func int test()
    {
      return call(new A) * 1000000 + call(new B) * 1000 + call(new C) + call_base(new C)
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(101101203, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestInterfaceInheritsFromTheSameNamespace()
  {
    var vm = MakeVM(@"
    interface A {
      func int Wrong()
    }
    namespace g {
      interface A {
        func int F()
      }
      interface B : A {
        func int G()
      }
      class C : B {
        func int F() { return 1 }
        func int G() { return 2 }
      }
    }
    func int test() {
      g.A a = new g.C
      g.B b = new g.C
      return a.F() + b.F() + b.G()
    }
    ");
    Assert.Equal(4, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async System.Threading.Tasks.Task TestInheritedInterfaceFromAnotherModule()
  {
    var files = MakeFiles(new System.Collections.Generic.Dictionary<string, string>()
    {
      { "main.bhl", @"
      import ""units""
      class C : B {
        func int F() { return 1 }
        func int G() { return 2 }
      }
      func int test() {
        var c = new C
        return f(c) + g(c)
      }
      " },
      { "units.bhl", @"
      interface A {
        func int F()
      }
      interface B : A {
        func int G()
      }
      func int f(A a) { return a.F() }
      func int g(B b) { return f(b) + b.G() }
      " }
    });

    for(int i = 0; i < 2; ++i)
    {
      var exec = new CompilationExecutor();
      var vm = await MakeVM(files, use_cache: true, executor: exec);
      vm.LoadModule("main");
      Assert.Equal(4, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
      Assert.Equal(i, exec.cache_hits);
      System.IO.File.AppendAllText(files[0], "\nfunc foo() {}\n");
      System.IO.File.SetLastWriteTimeUtc(files[0], System.DateTime.UtcNow.AddSeconds(1));
    }
  }
}
