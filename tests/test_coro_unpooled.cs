using System.Text;
using bhl;
using Xunit;

//A coroutine the pool never handed out: a binding which built its own, or one from another
//backend with its own free lists. The VM drives it like any other and drops it at the end
//instead of pushing it into a pool it didn't come from
public class TestCoroUnpooled : BHL_TestBase
{
  class Unpooled : Coroutine
  {
    public static int destructs;

    int left;

    public override void Tick(VM.ExecState exec)
    {
      if(left == 0)
        left = (int)exec.stack.PopRelease().num;

      if(--left > 0)
        exec.status = BHS.RUNNING;
    }

    public override void Destruct(VM.ExecState exec)
    {
      left = 0;
      ++destructs;
    }
  }

  static void BindWaitUnpooled(Types ts)
  {
    ts.ns.Define(new FuncSymbolNative(new Origin(), "WaitUnpooled", FuncAttrib.Coro, Types.Void, 0,
      (VM.ExecState exec, FuncArgsInfo args_info) =>
      {
        //NOTE: deliberately not CoroutinePool.New - this one owns itself
        return new Unpooled();
      },
      new FuncArgSymbol("ticks", Types.Int)
    ));
  }

  [Fact]
  public void TestVMDrivesAndDropsIt()
  {
    string bhl = @"
    coro func test() {
      yield WaitUnpooled(3)
      trace(""DONE"")
    }
    ";

    Unpooled.destructs = 0;

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindWaitUnpooled(ts); BindTrace(ts, log); });

    var fb = vm.Start("test");
    //it suspends for the ticks it was given, then finishes
    Assert.True(vm.Tick());
    Assert.True(vm.Tick());
    Assert.False(vm.Tick());

    AssertEqual("DONE", log.ToString());
    //destructed exactly as a pooled one would be, just not recycled
    Assert.Equal(1, Unpooled.destructs);
    CommonChecks(vm);
  }
}
