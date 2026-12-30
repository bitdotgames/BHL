using System.Text;
using bhl;
using Xunit;

//'?.' in a call statement: a link holding null drops the rest of the statement. Only there -
//an expression would need a value and there is no honest one to invent
public class TestNullCond : BHL_TestBase
{
  [Fact]
  public void TestSkipsWhenTheRootIsNull()
  {
    string bhl = @"
    class Inner {
      func hey() {
        trace(""HEY"")
      }
    }

    class Outer {
      Inner inner
    }

    func test() {
      Outer o = null
      o?.inner?.hey()
      trace(""AFTER"")
    }
    ";

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindTrace(ts, log); });
    Execute(vm, "test");
    AssertEqual("AFTER", log.ToString());
    CommonChecks(vm);
  }

  [Fact]
  public void TestSkipsWhenReceiverIsNull()
  {
    string bhl = @"
    class Inner {
      func hey() {
        trace(""HEY"")
      }
    }

    class Outer {
      Inner inner
    }

    func test() {
      Outer o = new Outer
      o?.inner?.hey()
      trace(""AFTER"")
    }
    ";

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindTrace(ts, log); });
    Execute(vm, "test");
    //inner is null, so hey() never runs and the statement after it still does
    AssertEqual("AFTER", log.ToString());
    CommonChecks(vm);
  }

  [Fact]
  public void TestRunsWhenNothingIsNull()
  {
    string bhl = @"
    class Inner {
      func hey() {
        trace(""HEY"")
      }
    }

    class Outer {
      Inner inner
    }

    func test() {
      Outer o = new Outer
      o.inner = new Inner
      o?.inner?.hey()
      trace(""AFTER"")
    }
    ";

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindTrace(ts, log); });
    Execute(vm, "test");
    AssertEqual("HEYAFTER", log.ToString());
    CommonChecks(vm);
  }

  [Fact]
  public void TestResultOfASkippedCallIsNotLeftBehind()
  {
    string bhl = @"
    class Inner {
      func int get() {
        return 42
      }
    }

    class Outer {
      Inner inner
    }

    func test() {
      Outer o = new Outer
      o?.inner?.get()
      trace(""AFTER"")
    }
    ";

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindTrace(ts, log); });
    Execute(vm, "test");
    AssertEqual("AFTER", log.ToString());
    //CommonChecks is the point here: a short circuit must leave the stack as it found it
    CommonChecks(vm);
  }

  //a native class standing for a value: never null, so the compiler refuses the question
  static void BindVec(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Vec",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new object(), type); }
    );
    cl.is_value_type = true;

    cl.Define(new FuncSymbolNative(new Origin(), "Len", ts.T("int"),
      delegate(VM.ExecState exec, FuncArgsInfo args_info)
      {
        exec.stack.PopRelease();
        exec.stack.Push(Val.NewInt(1));
        return null;
      }
    ));

    cl.Setup();
    ts.ns.Define(cl);
  }

  [Fact]
  public void TestValueTypeComparedWithNullIsAnError()
  {
    string bhl = @"
    func test() {
      Vec v = new Vec
      if(v == null) {
      }
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl, BindVec); },
      "'Vec' is a value type, it is never null"
    );
  }

  [Fact]
  public void TestValueTypeComparedNotEqualWithNullIsAnError()
  {
    string bhl = @"
    func test() {
      Vec v = new Vec
      if(v != null) {
      }
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl, BindVec); },
      "'Vec' is a value type, it is never null"
    );
  }

  [Fact]
  public void TestValueTypeComparedWithNullTheOtherWayIsAnError()
  {
    string bhl = @"
    func test() {
      Vec v = new Vec
      if(null != v) {
      }
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl, BindVec); },
      "'Vec' is a value type, it is never null"
    );
  }

  [Fact]
  public void TestValueTypeAssignedNullIsAnError()
  {
    string bhl = @"
    func test() {
      Vec v = null
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl, BindVec); },
      "incompatible types"
    );
  }

  [Fact]
  public void TestValueTypeDefaultArgNullIsAnError()
  {
    string bhl = @"
    func Foo(Vec v = null) {
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl, BindVec); },
      "incompatible types"
    );
  }

  [Fact]
  public void TestNullCondOnAValueTypeIsAnError()
  {
    string bhl = @"
    func test() {
      Vec v = new Vec
      v?.Len()
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl, BindVec); },
      "'Vec' is a value type, it is never null"
    );
  }

  //an ordinary native class is unaffected
  [Fact]
  public void TestANativeClassIsStillNullableByDefault()
  {
    string bhl = @"
    func bool test() {
      Foo f = null
      return f == null
    }
    ";

    var ts_fn = new System.Action<Types>((ts) => {
      var cl = new ClassSymbolNative(new Origin(), "Foo",
        delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(new object(), type); }
      );
      cl.Setup();
      ts.ns.Define(cl);
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Fact]
  public void TestNotAllowedInAnExpression()
  {
    string bhl = @"
    class Inner {
      func int get() {
        return 42
      }
    }

    class Outer {
      Inner inner
    }

    func test() {
      Outer o = new Outer
      int x = o?.inner.get()
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl); },
      "'?.' is only allowed in a call statement"
    );
  }

  [Fact]
  public void TestNotAllowedInAnArgument()
  {
    string bhl = @"
    class Inner {
      func int get() {
        return 42
      }
    }

    class Outer {
      Inner inner
    }

    func take(int v) {
    }

    func test() {
      Outer o = new Outer
      take(o?.inner.get())
    }
    ";

    AssertError<System.Exception>(
      delegate() { Compile(bhl); },
      "'?.' is only allowed in a call statement"
    );
  }

  //0 has the same data as null
  [Theory]
  [InlineData("any a = 0", false)]
  [InlineData("any a = 0.0", false)]
  [InlineData("any a = false", false)]
  [InlineData("any a = E.A", false)]
  [InlineData("any a = \"\"", false)]
  [InlineData("any a = null", true)]
  [InlineData("C c = null\n any a = c", true)]
  [InlineData("string s = null\n any a = s", true)]
  public void TestAnyIsNull(string decl, bool result)
  {
    var vm = MakeVM(@"
    enum E { A = 0 }
    class C { }
    func bool eq() {
" + decl + @"
      return a == null
    }
    func bool rev() {
" + decl + @"
      return null == a
    }
    func bool ne() {
" + decl + @"
      return a != null
    }
    func int idx() {
" + decl + @"
      []any arr = [a]
      return arr.IndexOf(null)
    }");
    Assert.Equal(result, Execute(vm, "eq").Stack.Pop().bval);
    Assert.Equal(result, Execute(vm, "rev").Stack.Pop().bval);
    Assert.Equal(!result, Execute(vm, "ne").Stack.Pop().bval);
    Assert.Equal(result ? 0 : -1, Execute(vm, "idx").Stack.Pop().num);
    CommonChecks(vm);
  }
}
