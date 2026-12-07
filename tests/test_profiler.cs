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

    public void Tick()
    {
      events.Add("|");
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
      prof.Tick();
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
      Assert.Equal(0, prof.depth);
    Assert.Equal(0, prof.depth);

    Assert.Contains("B:wait", prof.events);
    Assert.Contains("R:wait", prof.events);
    //the branch's copy of test's frame is not sampled again
    Assert.Single(prof.events.FindAll(e => e == "B:test"));
    //once in the second branch, once in the defer of the cancelled first one
    Assert.Equal(2, prof.events.FindAll(e => e == "B:twice").Count);
    CommonChecks(vm);

    vm = MakeVM(bhl);
    vm.profiler = stats;
    vm.Start("test");
    while(vm.Tick()) {}
    var dump = stats.Dump();
    Assert.Contains("twice", dump);
    Assert.Contains("ParalBlock", dump);
  }
}
#endif
