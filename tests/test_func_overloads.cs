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

  //NOTE: a class resolves a member by name alone, so until that changes an overloaded method
  //      would silently hand every call the first one - better refused than wrong
  [Fact]
  public void TestClassMethodsDoNotOverloadYet()
  {
    AssertError<SymbolError>(
      delegate() {
        var ts = new Types();
        var cl = new ClassSymbolNative(new Origin(), "Foo");
        ts.ns.Define(cl);

        cl.Define(new FuncSymbolNative(new Origin(), "Bar", ts.T("int"),
          delegate(VM.ExecState exec, FuncArgsInfo args_info) { return null; },
          new FuncArgSymbol("v", ts.T("int"))
        ));
        cl.Define(new FuncSymbolNative(new Origin(), "Bar", ts.T("float"),
          delegate(VM.ExecState exec, FuncArgsInfo args_info) { return null; },
          new FuncArgSymbol("v", ts.T("float"))
        ));
      },
      "already defined symbol 'Bar'"
    );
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
}
