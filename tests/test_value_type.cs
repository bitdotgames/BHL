using System;
using bhl;
using Xunit;

public class TestValueType : BHL_TestBase
{
  [Fact]
  public void TestSetGetAttributeOnEncoded()
  {
    string bhl = @"

    func int test()
    {
      IntStruct s = {}
      s.n = 100
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var c = Compile(bhl, ts_fn);

    var expected =
        new ModuleCompiler()
          .UseCode()
          .EmitChain(Opcodes.Frame, new int[] { 1, 1 })
          .EmitChain(Opcodes.New, new int[] { TypeIdx(c, c.ns.T("IntStruct")) })
          .EmitChain(Opcodes.SetVar, new int[] { 0 })
          .EmitChain(Opcodes.Constant, new int[] { ConstIdx(c, 100) })
          .EmitChain(Opcodes.SetVarAttr, new int[] { 0, 0 })
          .EmitChain(Opcodes.GetVarAttr, new int[] { 0, 0 })
          .EmitChain(Opcodes.Return)
      ;
    AssertEqual(c, expected);

    var vm = MakeVM(c, ts_fn);
    Assert.Equal(100, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSetGetAttributeForObjUnsafe()
  {
    string bhl = @"

    func int test()
    {
      IntStruct s = {}
      s.n = 100
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObjUnsafe(ts); });
    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(100, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSetGetAttributeForObj()
  {
    string bhl = @"

    func int test()
    {
      IntStruct s = {}
      s.n = 100
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });
    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(100, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestChangeAttributeOnACopyEncoded()
  {
    string bhl = @"

    func int,int test()
    {
      IntStruct s1 = {}
      s1.n = 1
      IntStruct s2 = s1
      s2.n = 100
      return s1.n, s2.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(1, stack.Pop().num);
    Assert.Equal(100, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestChangeAttributeOnACopyObj()
  {
    string bhl = @"

    func int,int test()
    {
      IntStruct s1 = {}
      s1.n = 1
      IntStruct s2 = s1
      s2.n = 100
      return s1.n, s2.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(1, stack.Pop().num);
    Assert.Equal(100, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestChangeAttributeOnACopyUnsafe()
  {
    string bhl = @"

    func int,int test()
    {
      IntStruct s1 = {}
      s1.n = 1
      IntStruct s2 = s1
      s2.n = 100
      return s1.n, s2.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObjUnsafe(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(1, stack.Pop().num);
    Assert.Equal(100, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestChangeAttributeOnCapturedValueEncoded()
  {
    string bhl = @"

    func int test()
    {
      IntStruct s1 = {}
      s1.n = 1
      func () {
        s1.n = 100
      }()
      return s1.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(100, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnEncoded()
  {
    string bhl = @"

    func int test()
    {
      IntStruct s = {}
      s.n = 100
      s.Add(10)
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var c = Compile(bhl, ts_fn);

    var expected =
        new ModuleCompiler()
          .UseCode()
          .EmitChain(Opcodes.Frame, new int[] { 1, 1 })
          .EmitChain(Opcodes.New, new int[] { TypeIdx(c, c.ns.T("IntStruct")) })
          .EmitChain(Opcodes.SetVar, new int[] { 0 })
          .EmitChain(Opcodes.Constant, new int[] { ConstIdx(c, 100) })
          .EmitChain(Opcodes.SetVarAttr, new int[] { 0, 0 })
          .EmitChain(Opcodes.GetVar, new int[] { 0 })
          .EmitChain(Opcodes.Constant, new int[] { ConstIdx(c, 10) })
          .EmitChain(Opcodes.CallVarMethodNative, new int[] { 0, 1, 1 })
          .EmitChain(Opcodes.GetVarAttr, new int[] { 0, 0 })
          .EmitChain(Opcodes.Return)
      ;
    AssertEqual(c, expected);

    var vm = MakeVM(c, ts_fn);
    Assert.Equal(110, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnEncoded2()
  {
    string bhl = @"

    func int,int test()
    {
      IntStruct s1 = {}
      s1.n = 100
      var s2 = s1
      s2.Add(10)
      return s1.n, s2.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(100, stack.Pop().num);
    Assert.Equal(110, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnUnsafe()
  {
    string bhl = @"

    func int,int test()
    {
      IntStruct s1 = {}
      s1.n = 100
      var s2 = s1
      s2.Add(10)
      return s1.n, s2.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObjUnsafe(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(100, stack.Pop().num);
    Assert.Equal(110, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnObj()
  {
    string bhl = @"

    func int,int test()
    {
      IntStruct s1 = {}
      s1.n = 100
      var s2 = s1
      s2.Add(10)
      return s1.n, s2.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(100, stack.Pop().num);
    Assert.Equal(110, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnRefEncoded()
  {
    string bhl = @"
    func add(ref IntStruct s)
    {
      s.Add(10)
    }

    func int test()
    {
      IntStruct s1 = {}
      s1.n = 100
      add(ref s1)
      return s1.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(110, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnRefObj()
  {
    string bhl = @"
    func add(ref IntStruct s)
    {
      s.Add(10)
    }

    func int test()
    {
      IntStruct s1 = {}
      s1.n = 100
      add(ref s1)
      return s1.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(110, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnRefObjUnsafe()
  {
    string bhl = @"
    func add(ref IntStruct s)
    {
      s.Add(10)
    }

    func int test()
    {
      IntStruct s1 = {}
      s1.n = 100
      add(ref s1)
      return s1.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObjUnsafe(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    Assert.Equal(110, stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnTempEncoded()
  {
    string bhl = @"

    func IntStruct make()
    {
      IntStruct s1 = {n: 100}
      return s1
    }

    func test()
    {
      make().Add(10)
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    Execute(vm, "test");
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnTempObj()
  {
    string bhl = @"

    func IntStruct make()
    {
      IntStruct s1 = {n: 100}
      return s1
    }

    func test()
    {
      make().Add(10)
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    //for this special case 'obj' is not cleared because the
    //method binding sets 'obj' directly in memory slot
    Assert.NotNull(stack.vals[0].obj);
    stack.vals[0].obj = null;
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnTempUnsafeObj()
  {
    string bhl = @"

    func IntStruct make()
    {
      IntStruct s1 = {n: 100}
      return s1
    }

    func test()
    {
      make().Add(10)
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObjUnsafe(ts); });

    var vm = MakeVM(bhl, ts_fn);
    var stack = Execute(vm, "test").Stack;
    //for this special case 'obj' is not cleared because the
    //method binding sets 'obj' directly in memory slot
    Assert.NotNull(stack.vals[0].obj);
    stack.vals[0].obj = null;
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAttrOnGlobalEncoded()
  {
    string bhl = @"

    IntStruct s = {}

    class Garbage
    {}

    func int test()
    {
      Garbage dummy1
      Garbage dummy2
      s.n = 100
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(100, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnGlobalEncoded()
  {
    string bhl = @"

    IntStruct s = {}

    class Garbage
    {}

    func int test()
    {
      Garbage dummy1
      Garbage dummy2
      s.Add(10)
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructEncoded(ts); });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(10, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallAddMethodOnNestedObj()
  {
    string bhl = @"

    class Master
    {
      IntStruct s
    }

    Master m = {s : {n: 100}}

    func int test()
    {
      Master dummy1
      Master dummy2
      m.s.Add(10)
      return m.s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });

    var vm = MakeVM(bhl, ts_fn);
    //It's an expected behavior of a value type
    Assert.Equal(100, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSetAttrOnNestedObj()
  {
    string bhl = @"

    class Master
    {
      IntStruct s
    }

    Master m = {s : {n: 100}}

    func int test()
    {
      Master dummy1
      Master dummy2
      m.s.n = 10
      return m.s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObj(ts); });

    var vm = MakeVM(bhl, ts_fn);
    //It's an expected behavior of a value type
    Assert.Equal(100, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCallMethodInParalBranch()
  {
    string bhl = @"

    coro func int test()
    {
      IntStruct s = {}
      s.n = 100
      paral {
         { yield() }
         { s.Add(10) }
      }
      return s.n
    }
    ";

    var ts_fn = new Action<Types>((ts) => { BindIntStructAsObjUnsafe(ts); });
    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(110, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  static void BindMarkedIntStruct(Types ts)
  {
    BindIntStructEncoded(ts);
    ((ClassSymbolNative)ts.ns.Resolve("IntStruct")).is_value_type = true;
  }

  const string LostWriteDecls = @"
    class Master
    {
      IntStruct s
      static IntStruct st
      func SetThis() { %THIS% }
    }
    class Outer
    {
      Master m
    }
    IntStruct g
    func IntStruct make() { return new IntStruct }
    func set(ref IntStruct r) { r.n = 10 }
  ";

  [Theory]
  [InlineData("m.s.n = 10")]
  [InlineData("m.s.n += 10")]
  [InlineData("m.s.n++")]
  [InlineData("o.m.s.n = 10")]
  [InlineData("a[0].n = 10")]
  [InlineData("(m.s).n = 10")]
  [InlineData("make().n = 10")]
  public void TestWriteToAFieldOfAValueTypeCopyIsAnError(string stmt)
  {
    AssertError<Exception>(
      () => Compile(LostWriteDecls.Replace("%THIS%", "") + @"
      func test() {
        Master m = {}
        Outer o = {m: {}}
        []IntStruct a = [{n: 1}]
        " + stmt + @"
      }", BindMarkedIntStruct),
      "'IntStruct' is a value type, the change of its copy would be lost"
    );
  }

  [Fact]
  public void TestWriteToAFieldOfAValueTypeCopyViaThisIsAnError()
  {
    AssertError<Exception>(
      () => Compile(LostWriteDecls.Replace("%THIS%", "this.s.n = 10"), BindMarkedIntStruct),
      "'IntStruct' is a value type, the change of its copy would be lost"
    );
  }

  [Theory]
  [InlineData("v.n = 10\n return v.n")]
  [InlineData("v.n += 9\n return v.n")]
  [InlineData("(v).n = 10\n return v.n")]
  [InlineData("((v)).n = 10\n return v.n")]
  [InlineData("g.n = 10\n return g.n")]
  [InlineData("Master.st.n = 10\n return Master.st.n")]
  [InlineData("set(ref v)\n return v.n")]
  [InlineData("func() { v.n = 10 }()\n return v.n")]
  [InlineData("m.s = {n: 10}\n return m.s.n")]
  [InlineData("v.n = 10\n m.s = v\n return m.s.n")]
  public void TestWriteToAFieldOfAValueTypeVariable(string body)
  {
    var vm = MakeVM(LostWriteDecls.Replace("%THIS%", "") + @"
      func int test() {
        Master m = {}
        IntStruct v = {n: 1}
        " + body + @"
      }", BindMarkedIntStruct);
    Assert.Equal(10, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }
}
