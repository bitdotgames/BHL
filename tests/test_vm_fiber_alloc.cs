using System;
using bhl;
using Xunit;

// Starting and running a fiber is meant to be allocation free - everything it needs is pooled.
// This guards that: a single boxing call on the path costs a few dozen bytes per fiber, which
// on a spawn wave is tens of KB of garbage.
public class TestVMFiberAlloc : BHL_TestBase
{
  static long Measure(Action a)
  {
    a();
    a();
    long before = GC.GetAllocatedBytesForCurrentThread();
    a();
    return GC.GetAllocatedBytesForCurrentThread() - before;
  }

  [Theory]
  [InlineData("coro func w() { }")]
  [InlineData("coro func w() { yield() }")]
  [InlineData("func w() { }")]
  public void StartingFibersAllocatesNothing(string bhl)
  {
    const int N = 100;

    var vm = MakeVM(bhl);
    vm.TryFindFuncAddr("w", out var addr);
    var fs = addr.fs;

    long allocated = Measure(() => {
      for(int i = 0; i < N; ++i)
        vm.Start(fs, new FuncArgsInfo(0), new StackList<Val>());
      while(vm.Tick())
      {}
    });

    Assert.True(allocated == 0, N + " fibers allocated " + allocated + " bytes");
    CommonChecks(vm);
  }
}
