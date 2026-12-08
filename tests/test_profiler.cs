#if BHL_PROFILER
using System.Collections.Generic;
using System.Text;
using bhl;
using Xunit;

public class TestProfiler : BHL_TestBase
{
  class Log : IProfiler
  {
    public List<string> events = new List<string>();
    public int depth;

    public void Begin(string name, ProfilerSample kind)
    {
      ++depth;
      events.Add("BRNC"[(int)kind] + ":" + name);
    }

    public void End()
    {
      --depth;
      events.Add("E");
    }
  }

  [Fact]
  public void TestSamplesAreClosedOnSuspendAndReopenedOnResume()
  {
    string bhl = @"
    coro func inner() {
      trace(""A"")
      yield()
    }

    coro func test() {
      yield inner()
      trace(""B"")
    }
    ";

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindTrace(ts, log); });
    var prof = new Log();
    vm.profiler = prof;

    vm.Start("test");
    while(vm.Tick())
    {
      Assert.Equal(0, prof.depth);
      //a tick boundary
      prof.events.Add("|");
    }

    AssertEqual("AB", log.ToString());
    AssertEqual(
      "B:test B:inner N:trace E N:$yield E C:CoroutineYield E E E | " +
      "R:test R:inner C:CoroutineYield E E N:trace E E",
      string.Join(" ", prof.events));
    CommonChecks(vm);
  }

  [Fact]
  public void TestParalBranchesAndDefersStayBalanced()
  {
    string bhl = @"
    func int twice(int a) {
      return a * 2
    }

    coro func wait() {
      defer {
        twice(1)
      }
      yield()
      yield()
    }

    coro func test() {
      paral {
        {
          yield wait()
        }
        {
          yield()
          twice(2)
        }
      }
    }
    ";

    var vm = MakeVM(bhl);
    var stats = new ProfilerStats();
    var prof = new Log();
    vm.profiler = prof;

    vm.Start("test");
    while(vm.Tick())
    {
      Assert.Equal(0, prof.depth);
      prof.events.Add("|");
    }
    Assert.Equal(0, prof.depth);

    AssertEqual(
      //both branches run up to their yield; the branch's copy of test's frame is not sampled again
      "B:test C:ParalBlock B:wait N:$yield E C:CoroutineYield E E N:$yield E C:CoroutineYield E E E | " +
      //the second branch finishes first
      "R:test C:ParalBlock R:wait C:CoroutineYield E N:$yield E C:CoroutineYield E E C:CoroutineYield E B:twice E E " +
      //the cancelled first one runs its defer
      "R:wait B:twice E E E",
      string.Join(" ", prof.events));
    CommonChecks(vm);

    vm = MakeVM(bhl);
    vm.profiler = stats;
    vm.Start("test");
    while(vm.Tick()) {}
    var dump = stats.Dump();
    Assert.Contains("twice", dump);
    Assert.Contains("ParalBlock", dump);
    Assert.Contains("ms  bhl total", dump);
    Assert.Contains("ms  native total", dump);
    Assert.Contains("max ms", dump);
  }

  [Fact]
  public void TestTotals()
  {
    string bhl = @"
    coro func test() {
      paral {
        {
          yield()
          trace(""A"")
        }
        {
          yield suspend()
        }
      }
    }
    ";

    var log = new StringBuilder();
    var vm = MakeVM(bhl, (ts) => { BindTrace(ts, log); });
    var totals = new ProfilerTotals();
    vm.profiler = totals;

    vm.Start("test");
    while(vm.Tick()) {}

    AssertEqual("A", log.ToString());
    var dump = totals.Dump();
    Assert.Contains("vm (script functions, paral blocks)", dump);
    Assert.Contains("native calls", dump);
    //test, ParalBlock, $yield, CoroutineYield, suspend, CoroutineSuspend in tick 1;
    //test, ParalBlock, CoroutineYield, trace in tick 2: a Begin and an End each
    Assert.Contains("measuring 20 events", dump);
    CommonChecks(vm);
  }
}
#endif
