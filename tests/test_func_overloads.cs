using bhl;
using Xunit;

//Stage 1: native funcs may share a name when their signatures differ, and a call picks the
//one its arguments fit. No promotion yet - int is not tried against a float parameter
public class TestFuncOverloads : BHL_TestBase
{
  static void BindAbs(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "Abs", ts.T("int"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var v = exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewInt(v < 0 ? -v : v));
        return null;
      },
      new FuncArgSymbol("v", ts.T("int"))
    ));

    ts.ns.Define(new FuncSymbolNative(new Origin(), "Abs", ts.T("float"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var v = exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewFlt(v < 0 ? -v : v));
        return null;
      },
      new FuncArgSymbol("v", ts.T("float"))
    ));
  }

  //an overload taking two args, to check selection by arity too
  static void BindMin(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "Min", ts.T("int"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        var b = exec.stack.PopRelease().num;
        var a = exec.stack.PopRelease().num;
        exec.stack.Push(Val.NewInt(a < b ? a : b));
        return null;
      },
      new FuncArgSymbol("a", ts.T("int")),
      new FuncArgSymbol("b", ts.T("int"))
    ));

    ts.ns.Define(new FuncSymbolNative(new Origin(), "Min", ts.T("string"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        exec.stack.PopRelease();
        exec.stack.Push(Val.NewStr("str"));
        return null;
      },
      new FuncArgSymbol("s", ts.T("string"))
    ));
  }

  [Fact]
  public void TestTwoNativesShareANameWhenSignaturesDiffer()
  {
    string bhl = @"
    func int test_int() {
      return Abs(-3)
    }

    func float test_flt() {
      return Abs(-3.5)
    }
    ";

    var vm = MakeVM(bhl, BindAbs);
    Assert.Equal(3, Execute(vm, "test_int").Stack.Pop().num);
    Assert.Equal(3.5, Execute(vm, "test_flt").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestOverloadPickedByArity()
  {
    string bhl = @"
    func int test_two() {
      return Min(4, 2)
    }

    func string test_one() {
      return Min(""a"")
    }
    ";

    var vm = MakeVM(bhl, BindMin);
    Assert.Equal(2, Execute(vm, "test_two").Stack.Pop().num);
    Assert.Equal("str", Execute(vm, "test_one").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSameSignatureTwiceIsStillAnError()
  {
    AssertError<SymbolError>(
      delegate() {
        var ts = new Types();
        BindAbs(ts);
        ts.ns.Define(new FuncSymbolNative(new Origin(), "Abs", ts.T("int"),
          delegate(VM.ExecState exec, FuncArgsInfo args_info) { return null; },
          new FuncArgSymbol("v", ts.T("int"))
        ));
      },
      "already defined symbol 'Abs'"
    );
  }

  static void BindIFoo(Types ts)
  {
    var ifs = new InterfaceSymbolNative(new Origin(), "IFoo", null,
      new FuncSymbolNative(new Origin(), "Bar", ts.T("int"), null,
        new FuncArgSymbol("v", ts.T("int"))),
      new FuncSymbolNative(new Origin(), "Bar", ts.T("string"), null,
        new FuncArgSymbol("v", ts.T("string")))
    );
    ifs.Setup();
    ts.ns.Define(ifs);
  }

  static void BindFoo(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Foo",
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
  public void TestClassMethodsOverload()
  {
    string bhl = @"
    func int test_int() {
      Foo f = new Foo
      return f.Twice(21)
    }

    func string test_str() {
      Foo f = new Foo
      return f.Twice(""ab"")
    }
    ";

    var vm = MakeVM(bhl, BindFoo);
    Assert.Equal(42, Execute(vm, "test_int").Stack.Pop().num);
    Assert.Equal("abab", Execute(vm, "test_str").Stack.Pop().str);
    CommonChecks(vm);
  }

  static ClassSymbolNative MakeFooImpl(Types ts, bool both)
  {
    var cl = new ClassSymbolNative(new Origin(), "Foo",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new object(), type); }
    );

    cl.Define(new FuncSymbolNative(new Origin(), "Bar", ts.T("int"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info) { return null; },
      new FuncArgSymbol("v", ts.T("int"))
    ));

    if(both)
    {
      cl.Define(new FuncSymbolNative(new Origin(), "Bar", ts.T("string"),
        delegate(VM.ExecState exec, FuncArgsInfo args_info) { return null; },
        new FuncArgSymbol("v", ts.T("string"))
      ));
    }

    cl.SetSuperClassAndInterfaces(null, new InterfaceSymbol[] {
      (InterfaceSymbol)ts.ns.Resolve("IFoo")
    });
    return cl;
  }

  //NOTE: an interface may carry several signatures under one name, and a class satisfies it
  //      only by implementing each of them - the first method under that name will not do
  [Fact]
  public void TestInterfaceCarriesOverloads()
  {
    var ts = new Types();
    BindIFoo(ts);

    var ifs = (InterfaceSymbol)ts.ns.Resolve("IFoo");
    Assert.Equal(2, ifs.ResolveAll("Bar").Count);

    //implementing both signatures is accepted
    MakeFooImpl(ts, both: true).Setup();
  }

  [Fact]
  public void TestImplementingOnlyOneOverloadIsAnError()
  {
    AssertError<SymbolError>(
      delegate() {
        var ts = new Types();
        BindIFoo(ts);
        MakeFooImpl(ts, both: false).Setup();
      },
      "doesn't implement interface 'IFoo'"
    );
  }

  [Fact]
  public void TestScriptFuncsOverload()
  {
    string bhl = @"
    func int twice(int v) {
      return v * 2
    }

    func string twice(string v) {
      return v + v
    }

    func int test_int() {
      return twice(21)
    }

    func string test_str() {
      return twice(""ab"")
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(42, Execute(vm, "test_int").Stack.Pop().num);
    Assert.Equal("abab", Execute(vm, "test_str").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptFuncSameSignatureTwiceIsAnError()
  {
    string bhl = @"
    func int twice(int v) {
      return v * 2
    }

    func int twice(int other) {
      return other
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl); },
      "already defined symbol 'twice'"
    );
  }

  //a script func overloading a native one, which is the case that found the bug: a script
  //func is defined before its signature is parsed
  [Fact]
  public void TestScriptFuncOverloadsANative()
  {
    string bhl = @"
    func int Abs(int a, int b) {
      return a + b
    }

    func int test() {
      return Abs(-3) + Abs(1, 2)
    }
    ";

    var vm = MakeVM(bhl, BindAbs);
    Assert.Equal(6, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptClassMethodsOverload()
  {
    string bhl = @"
    class Foo {
      func int twice(int v) {
        return v * 2
      }

      func string twice(string v) {
        return v + v
      }
    }

    func int test_int() {
      Foo f = new Foo
      return f.twice(21)
    }

    func string test_str() {
      Foo f = new Foo
      return f.twice(""ab"")
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(42, Execute(vm, "test_int").Stack.Pop().num);
    Assert.Equal("abab", Execute(vm, "test_str").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptClassMethodSameSignatureTwiceIsAnError()
  {
    string bhl = @"
    class Foo {
      func int twice(int v) {
        return v * 2
      }

      func int twice(int other) {
        return other
      }
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl); },
      "already defined symbol 'twice'"
    );
  }

  [Fact]
  public void TestScriptInterfaceMethodsOverload()
  {
    string bhl = @"
    interface IFoo {
      func int twice(int v)
      func string twice(string v)
    }

    class Foo : IFoo {
      func int twice(int v) {
        return v * 2
      }

      func string twice(string v) {
        return v + v
      }
    }

    func int test_int() {
      IFoo f = new Foo
      return f.twice(21)
    }

    func string test_str() {
      IFoo f = new Foo
      return f.twice(""ab"")
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(42, Execute(vm, "test_int").Stack.Pop().num);
    Assert.Equal("abab", Execute(vm, "test_str").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestScriptClassMustImplementEveryInterfaceOverload()
  {
    string bhl = @"
    interface IFoo {
      func int twice(int v)
      func string twice(string v)
    }

    class Foo : IFoo {
      func int twice(int v) {
        return v * 2
      }
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl); },
      "doesn't implement interface 'IFoo'"
    );
  }

  [Fact]
  public void TestScriptInterfaceSameSignatureTwiceIsAnError()
  {
    string bhl = @"
    interface IFoo {
      func int twice(int v)
      func int twice(int other)
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl); },
      "already defined symbol 'twice'"
    );
  }

  //a host calling a script func by name has to be able to see all of them
  [Fact]
  public void TestTryFindFuncAddrsReturnsEveryOverload()
  {
    string bhl = @"
    func int twice(int v) {
      return v * 2
    }

    func string twice(string v) {
      return v + v
    }

    func int once(int v) {
      return v
    }
    ";

    var vm = MakeVM(bhl);

    var addrs = new System.Collections.Generic.List<VM.FuncAddr>();
    Assert.True(vm.TryFindFuncAddrs(new NamePath("twice"), addrs));
    Assert.Equal(2, addrs.Count);

    //the plain lookup still answers with one of them
    Assert.True(vm.TryFindFuncAddr(new NamePath("twice"), out var one));
    Assert.Equal("twice", one.fs.name);

    //a name carrying a single func gives a single element
    addrs.Clear();
    Assert.True(vm.TryFindFuncAddrs(new NamePath("once"), addrs));
    Assert.Single(addrs);

    addrs.Clear();
    Assert.False(vm.TryFindFuncAddrs(new NamePath("nope"), addrs));
    Assert.Empty(addrs);
  }

  //the point of handing back several: the caller tells them apart and runs the one it wanted
  [Fact]
  public void TestFuncAddrCarriesItsSignature()
  {
    string bhl = @"
    func int twice(int v) {
      return v * 2
    }

    func string twice(string v) {
      return v + v
    }
    ";

    var vm = MakeVM(bhl);

    var addrs = new System.Collections.Generic.List<VM.FuncAddr>();
    Assert.True(vm.TryFindFuncAddrs(new NamePath("twice"), addrs));

    VM.FuncAddr? taking_str = null;
    foreach(var a in addrs)
    {
      var sig = a.symbol.signature;
      Assert.Single(sig.arg_types);
      if(sig.arg_types[0].Get() == Types.String)
        taking_str = a;
    }

    Assert.True(taking_str.HasValue);
    Assert.Equal(Types.String, taking_str.Value.symbol.signature.return_type.Get());

    var fb = vm.Start(taking_str.Value.fs, new StackList<Val>(Val.NewStr("ab")));
    while(vm.Tick()) {}
    Assert.Equal("abab", fb.Stack.Pop().str);
  }

  [Fact]
  public void TestCallMatchingNoOverloadReports()
  {
    string bhl = @"
    func test() {
      Abs(""oops"")
    }
    ";

    AssertError<CompileErrorsException>(
      delegate() { Compile(bhl, BindAbs); },
      "incompatible types"
    );
  }

  [Fact]
  public async System.Threading.Tasks.Task TestOverloadsFromAnotherModule()
  {
    var files = MakeFiles(new System.Collections.Generic.Dictionary<string, string>()
    {
      { "algo.bhl", "func int f(int a, int b) { return a + b }\nfunc int f(int a) { return f(a, 10) }\n" },
      { "main.bhl", "import \"algo\"\nfunc int test() { return f(1) + f(1, 2) }\n" }
    });

    for(int i = 0; i < 2; ++i)
    {
      var exec = new CompilationExecutor();
      var vm = await MakeVM(files, use_cache: true, executor: exec);
      vm.LoadModule("main");
      Assert.Equal(14, Execute(vm, "test").Stack.Pop().num);
      Assert.Equal(i, exec.cache_hits);
      CommonChecks(vm);
      //the module with overloads is from the cache the next time
      System.IO.File.AppendAllText(files[1], "\nfunc foo() {}\n");
      System.IO.File.SetLastWriteTimeUtc(files[1], System.DateTime.UtcNow.AddSeconds(1));
    }
  }

  [Fact]
  public async System.Threading.Tasks.Task TestSameNameInDifferentModulesIsStillAConflict()
  {
    var files = MakeFiles(new System.Collections.Generic.Dictionary<string, string>()
    {
      { "a.bhl", "func int f(int a) { return 1 }\n" },
      { "b.bhl", "func int f(int a) { return 2 }\n" }
    });
    await Assert.ThrowsAnyAsync<System.Exception>(() => MakeVM(files));
  }
}
