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
}
