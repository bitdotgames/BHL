using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;
using bhl.spike.csharp;
using Xunit;
using Xunit.Abstractions;

// Does plain C# - no language of ours, no source generator - give BHL's semantics with BHL's
// allocation profile? The numbers to beat are the emitter's own, measured in
// tests/test_clr_emitter_perf.cs: a coro fib, paral, and 500 fibers at 0 bytes/run.
public class TestCLRCSharp
{
  readonly ITestOutputHelper _o;
  public TestCLRCSharp(ITestOutputHelper o) { _o = o; }

  //NOTE: the result rides on the caller, the way the emitter leaves it on the frame - a
  //      holder per call would be measuring the fixture rather than the mechanism
  static long _res;

  static async Coro FibCoro(long n)
  {
    if(n == 0) { _res = 0; return; }
    if(n == 1) { _res = 1; return; }

    await FibCoro(n - 1);
    long a = _res;
    await FibCoro(n - 2);
    _res = a + _res;
  }

  static async Coro Counts(int frames, int[] seen)
  {
    for(int i = 0; i < frames; ++i)
    {
      ++seen[0];
      await Coro.Yield();
    }
  }

  static async Coro Forever(int[] seen)
  {
    while(true)
    {
      ++seen[0];
      await Coro.Yield();
    }
  }

  static async Coro Guarded(List<string> log)
  {
    using var _ = new Defer(() => log.Add("cleanup"));
    while(true)
    {
      log.Add("tick");
      await Coro.Yield();
    }
  }

  static async Coro GuardedOuter(List<string> log)
  {
    using var _ = new Defer(() => log.Add("outer"));
    await Guarded(log);
  }

  //NOTE: the top of a tree has no parent to hand it back, so the driver does - without this
  //      every run allocates a fresh coro and the pool never sees one
  static int Drive(Node n)
  {
    int frames = 0;
    while(n.Tick())
      ++frames;
    n.Release();
    return frames;
  }

  [Fact]
  public void CoroRunsAndYieldsOncePerFrame()
  {
    var seen = new int[1];
    //NOTE: a coro runs to its first yield when it is called, as BHL's does - so four passes
    //      through the body cost the call plus three ticks
    Assert.Equal(3, Drive(Counts(4, seen)));
    Assert.Equal(4, seen[0]);
  }

  [Fact]
  public void AwaitingAChildRunsItToCompletion()
  {
    Drive(FibCoro(12));
    Assert.Equal(144, _res);
  }

  [Fact]
  public void ParalStopsAtTheFirstBranchToFinish()
  {
    var fast = new int[1];
    var slow = new int[1];
    var p = Paral.Any(Counts(2, fast), Forever(slow));
    Drive(p);

    Assert.Equal(2, fast[0]);
    //NOTE: the loser ran alongside the winner and stopped with it, never past
    Assert.Equal(2, slow[0]);
  }

  [Fact]
  public void ParalAllWaitsForEveryBranch()
  {
    var a = new int[1];
    var b = new int[1];
    Drive(Paral.All(Counts(2, a), Counts(5, b)));

    Assert.Equal(2, a[0]);
    Assert.Equal(5, b[0]);
  }

  [Fact]
  public void DeferRunsWhenParalCancelsTheBranch()
  {
    var log = new List<string>();
    var fast = new int[1];
    Drive(Paral.Any(Counts(1, fast), Guarded(log)));
    Assert.Contains("cleanup", log);
  }

  //NOTE: the innermost defer runs first, the way unwinding a stack does
  [Fact]
  public void DeferRunsAtEveryDepthInnermostFirst()
  {
    var log = new List<string>();
    var fast = new int[1];
    Drive(Paral.Any(Counts(1, fast), GuardedOuter(log)));
    Assert.Equal(new[] { "cleanup", "outer" },
      log.Where(x => x != "tick").ToArray());
  }

  //NOTE: two in one scope - 'using var _' twice would be a duplicate name, so whatever the
  //      form is it has to allow more than one
  [Fact]
  public void TwoDefersInOneScopeRunInReverse()
  {
    var log = new List<string>();
    {
      using var a = new Defer(() => log.Add("first"));
      using var b = new Defer(() => log.Add("second"));
      log.Add("body");
    }
    Assert.Equal(new[] { "body", "second", "first" }, log);
  }

  //NOTE: a plain func, which is where BHL's defer also works - one 'using' and as many
  //      cleanups as it likes
  static void PlainWithDefers(List<string> log)
  {
    using var d = Defers.New();
    d.Add(() => log.Add("first"));
    d.Add(() => log.Add("second"));
    log.Add("body");
  }

  [Fact]
  public void APlainFuncDefersToo()
  {
    var log = new List<string>();
    PlainWithDefers(log);
    Assert.Equal(new[] { "body", "second", "first" }, log);

    //NOTE: the scope's list comes back from a pool, so a second call must not see the first's
    var again = new List<string>();
    PlainWithDefers(again);
    Assert.Equal(new[] { "body", "second", "first" }, again);
  }

  [Fact]
  public void APlainFuncDefersEvenWhenItThrows()
  {
    var log = new List<string>();
    Action boom = () =>
    {
      using var d = Defers.New();
      d.Add(() => log.Add("cleanup"));
      throw new InvalidOperationException("boom");
    };
    Assert.Throws<InvalidOperationException>(boom);
    Assert.Equal(new[] { "cleanup" }, log);
  }

  // A coro has Coro.Defer, which is better than a scope in every way - it survives being
  // cancelled and needs no 'using'. Reaching for the plain func form inside one should not
  // compile at all, and being a ref struct is what says so.
  [Fact]
  public void TheScopeFormCannotBeUsedInsideACoro()
  {
    const string src = @"
using System;
using System.Collections.Generic;
using bhl.spike.csharp;
class Probe
{
  static async Coro Bad(List<string> log)
  {
    using var d = Defers.New();
    d.Add(() => log.Add(""x""));
    await Coro.Yield();
  }
}";
    var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(src);
    var refs = AppDomain.CurrentDomain.GetAssemblies()
      .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
      .Select(a => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(a.Location))
      .Cast<Microsoft.CodeAnalysis.MetadataReference>();
    var comp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("probe",
      new[] { tree }, refs,
      new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
        Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

    var ids = comp.GetDiagnostics()
      .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
      .Select(d => d.Id).ToList();
    //NOTE: 'cannot be declared in async methods' - the language enforces the split, so
    //      nothing here has to
    Assert.Contains("CS4012", ids);
  }

  static List<string> Analyze(string body)
  {
    string src = @"
using System;
using System.Collections.Generic;
using bhl.spike.csharp;
class Probe
{
" + body + @"
}";
    var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(src);
    var refs = AppDomain.CurrentDomain.GetAssemblies()
      .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
      .Select(a => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(a.Location))
      .Cast<Microsoft.CodeAnalysis.MetadataReference>();
    var comp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("probe",
      new[] { tree }, refs,
      new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
        Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

    var withs = comp.WithAnalyzers(
      System.Collections.Immutable.ImmutableArray.Create<DiagnosticAnalyzer>(
        new DeferAnalyzer()));
    return withs.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult()
      .Select(d => d.Id).ToList();
  }

  [Fact]
  public void DeferInACoroIsFine()
  {
    Assert.Empty(Analyze(@"
  static async Coro Ok(List<string> log)
  {
    Coro.Defer(() => log.Add(""x""));
    await Coro.Yield();
  }"));
  }

  [Fact]
  public void DeferInAPlainFuncIsAnError()
  {
    Assert.Equal(new[] { DeferAnalyzer.ID }, Analyze(@"
  static void Bad(List<string> log)
  {
    Coro.Defer(() => log.Add(""x""));
  }"));
  }

  [Fact]
  public void DeferInACoroLambdaIsFine()
  {
    Assert.Empty(Analyze(@"
  static Func<Coro> Ok(List<string> log)
  {
    return async () =>
    {
      Coro.Defer(() => log.Add(""x""));
      await Coro.Yield();
    };
  }"));
  }

  //NOTE: a plain local function inside a coro is the shape most likely to be written by
  //      accident - the defer reads as if it belonged to the coro around it
  [Fact]
  public void DeferInAPlainLocalFuncInsideACoroIsAnError()
  {
    Assert.Equal(new[] { DeferAnalyzer.ID }, Analyze(@"
  static async Coro Outer(List<string> log)
  {
    void Helper()
    {
      Coro.Defer(() => log.Add(""x""));
    }
    Helper();
    await Coro.Yield();
  }"));
  }

  //NOTE: block scope, which Coro.Defer has none of - BHL's defer inside a loop body runs
  //      once per iteration, and this is the shape that says whether C# can do the same
  static async Coro PerIteration(List<string> log, int n)
  {
    for(int i = 0; i < n; ++i)
    {
      using(Defer.On(log, static l => l.Add("end")))
      {
        log.Add("start");
        await Coro.Yield();
      }
    }
  }

  [Fact]
  public void AUsingBlockInACoroRunsOncePerIteration()
  {
    var log = new List<string>();
    Drive(PerIteration(log, 3));
    Assert.Equal(new[] { "start", "end", "start", "end", "start", "end" }, log);
  }

  [Fact]
  public void AUsingBlockInACoroRunsWhenCancelledMidBlock()
  {
    var log = new List<string>();
    var fast = new int[1];
    //NOTE: the branch is inside its block, parked on the yield, when paral drops it
    Drive(Paral.Any(Counts(1, fast), PerIteration(log, 99)));
    Assert.Equal(new[] { "start", "end" }, log);
  }

  static async Coro Branch(List<string> log, string tag)
  {
    Coro.Defer(log, tag, static (l, t) => l.Add(t));
    while(true)
      await Coro.Yield();
  }

  //NOTE: a block around a paral - cancelling the coro has to unwind the branches first and
  //      the block after, the way an inner scope closes before the one holding it
  static async Coro BlockAroundParal(List<string> log)
  {
    using(Defer.On(log, static l => l.Add("outer")))
    {
      await Paral.Any(Branch(log, "a"), Branch(log, "b"));
    }
  }

  [Fact]
  public void CancellingUnwindsTheBranchesThenTheBlockAroundThem()
  {
    var log = new List<string>();
    var fast = new int[1];
    Drive(Paral.Any(Counts(1, fast), BlockAroundParal(log)));
    Assert.Equal(new[] { "a", "b", "outer" }, log);
  }

  [Fact]
  public void ANestedParalUnwindsItsOwnBranches()
  {
    var log = new List<string>();
    var fast = new int[1];
    Drive(Paral.Any(
      Counts(1, fast),
      Paral.Any(Branch(log, "x"), Branch(log, "y"))));
    Assert.Equal(new[] { "x", "y" }, log);
  }

  //NOTE: the winner's own defers run too - it finished rather than being cancelled
  [Fact]
  public void TheBranchThatWinsAlsoDefers()
  {
    var log = new List<string>();
    Func<Coro> winner = async () =>
    {
      Coro.Defer(log, static l => l.Add("winner"));
      await Coro.Yield();
    };
    Drive(Paral.Any(winner(), Branch(log, "loser")));
    Assert.Equal(new[] { "winner", "loser" }, log);
  }

  [Fact]
  public void AnAwaitedCoroCallIsFine()
  {
    Assert.Empty(Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async Coro Ok() { await Inner(); }"));
  }

  [Fact]
  public void ADroppedCoroCallIsAnError()
  {
    Assert.Equal(new[] { DeferAnalyzer.DROPPED }, Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async Coro Bad() { Inner(); await Coro.Yield(); }"));
  }

  //NOTE: a branch handed to paral is not dropped - that is the whole point of passing it
  [Fact]
  public void ACoroPassedToParalIsFine()
  {
    Assert.Empty(Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async Coro Ok() { await Paral.Any(Inner(), Inner()); }"));
  }

  [Fact]
  public void ACoroHeldInAVariableIsFine()
  {
    Assert.Empty(Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async Coro Ok() { var c = Inner(); await c; }"));
  }

  //NOTE: dropping one from a plain func is the same mistake, and the likelier one - there is
  //      no 'await' available to forget
  [Fact]
  public void ADroppedCoroCallFromAPlainFuncIsAnError()
  {
    Assert.Equal(new[] { DeferAnalyzer.DROPPED }, Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static void Bad() { Inner(); }"));
  }

  //NOTE: the egg script's own defer - an object and the int belonging to it
  [Fact]
  public void ADeferHoldingAnObjectAndANumberRunsAndAllocatesNothing()
  {
    var log = new List<string>();
    Func<Coro> body = async () =>
    {
      Coro.Defer(log, 7, static (l, n) => l.Add("n=" + n));
      await Coro.Yield();
    };
    Drive(body());
    Assert.Equal(new[] { "n=7" }, log);

    long bytes = Bytes(() => { log.Clear(); Drive(EggDeferNum(log)); });
    Assert.Equal(0, bytes);
  }

  //NOTE: no string building in here - that would be measuring the concat
  static async Coro EggDeferNum(List<string> log)
  {
    Coro.Defer(log, 7, static (l, n) => { _n = n; _sink = l; });
    await Coro.Yield();
  }

  //NOTE: the host side - what Update() does, and what starting and stopping look like
  [Fact]
  public void TheHostTicksEverythingOncePerFrame()
  {
    var coros = new Coros();
    var a = new int[1];
    var b = new int[1];

    coros.Start(Counts(3, a));
    coros.Start(Counts(5, b));

    coros.Tick();
    Assert.Equal(2, a[0]);
    Assert.Equal(2, b[0]);

    //NOTE: the shorter one finishes and leaves, the other keeps going
    coros.Tick();
    coros.Tick();
    Assert.Equal(3, a[0]);
    Assert.Equal(1, coros.Count);
  }

  [Fact]
  public void StoppingOneUnwindsItAndLeavesTheRest()
  {
    var coros = new Coros();
    var log = new List<string>();
    var other = new int[1];

    var h = coros.Start(Guarded(log));
    coros.Start(Counts(9, other));
    coros.Tick();

    Assert.True(h.Running);
    Assert.True(coros.Stop(h));
    Assert.Contains("cleanup", log);
    Assert.False(h.Running);
    Assert.Equal(1, coros.Count);
  }

  //NOTE: a handle outlives the node, which goes back to the pool and is rented out again -
  //      stopping through a stale one must not reach whoever holds it now
  [Fact]
  public void AStaleHandleNamesNothing()
  {
    var coros = new Coros();
    var seen = new int[1];

    var h = coros.Start(Counts(1, seen));
    coros.Tick();
    coros.Tick();
    Assert.False(h.Running);

    coros.Start(Counts(9, seen));
    Assert.False(coros.Stop(h));
    Assert.Equal(1, coros.Count);
  }

  [Fact]
  public void OneStartedDuringATickJoinsTheNextFrame()
  {
    var coros = new Coros();
    var late = new int[1];
    Coros outer = coros;

    coros.Start(Coro.Do(outer, late, static async (c, n) =>
    {
      //NOTE: yield first, so the Start below really does happen inside a tick
      await Coro.Yield();
      c.Start(Counts(2, n));
      await Coro.Yield();
    }));

    coros.Tick();
    //NOTE: calling it ran it to its first yield, as BHL's does - what Start defers is when
    //      it gets ticked, not when it begins
    Assert.Equal(1, late[0]);
    coros.Tick();
    Assert.Equal(2, late[0]);
  }

  //NOTE: a Task here stands in for a UniTask - same lowering, same awaiter protocol, and
  //      this repo has no Unity in it
  static async Task<string> OrdinaryAsyncAwaitingACoro(Coros coros, List<string> log)
  {
    log.Add("before");
    await coros.Await(Counts(3, new int[1]));
    log.Add("after");
    return "done";
  }

  [Fact]
  public void AnOrdinaryAsyncMethodCanAwaitACoro()
  {
    var coros = new Coros();
    var log = new List<string>();

    var task = OrdinaryAsyncAwaitingACoro(coros, log);

    //NOTE: it got as far as the await and parked - nothing drives a coro but Tick
    Assert.Equal(new[] { "before" }, log);
    Assert.False(task.IsCompleted);

    for(int i = 0; i < 4; ++i)
      coros.Tick();

    Assert.Equal(new[] { "before", "after" }, log);
    Assert.True(task.IsCompleted);
    Assert.Equal("done", task.Result);
  }

  [Fact]
  public void StoppingACoroLetsItsAwaiterGo()
  {
    var coros = new Coros();
    var log = new List<string>();
    var seen = new int[1];

    CoroAwaiter awaiter = null;
    var h = default(Handle);
    var task = Task.Run(() => { });

    var inner = Counts(99, seen);
    h = coros.Start(inner);
    coros.Stop(h);
    Assert.False(h.Running);

    //NOTE: and through Await, the waiter is released rather than left parked forever
    var n2 = Counts(99, seen);
    var a2 = coros.Await(n2);
    var h2 = default(Handle);
    Assert.False(a2.IsCompleted);
    coros.StopAll();
    Assert.True(a2.IsCompleted);
  }

  //NOTE: the reverse - a coro waiting on something that is not a coro at all
  [Fact]
  public void ACoroCanWaitOnAnythingThatSaysWhenItIsDone()
  {
    var flag = new bool[1];
    var log = new List<string>();

    Func<Coro> body = async () =>
    {
      await Coro.Until(() => flag[0]);
      log.Add("resumed");
    };

    var coros = new Coros();
    coros.Start(body());
    coros.Tick();
    coros.Tick();
    Assert.Empty(log);

    flag[0] = true;
    coros.Tick();
    coros.Tick();
    Assert.Equal(new[] { "resumed" }, log);
  }

  //NOTE: does the compiler stop you awaiting a coro from an ordinary async method? If not,
  //      it parks on an awaiter that stores no continuation and never wakes
  [Fact]
  public void AwaitingACoroFromAnOrdinaryAsyncMethodCompiles()
  {
    string src = @"
using System;
using System.Threading.Tasks;
using bhl.spike.csharp;
class Probe
{
  static async Coro Inner() { await Coro.Yield(); }
  static async Task Bad() { await Inner(); }
}";
    var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(src);
    var refs = AppDomain.CurrentDomain.GetAssemblies()
      .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
      .Select(a => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(a.Location))
      .Cast<Microsoft.CodeAnalysis.MetadataReference>();
    var comp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("probe",
      new[] { tree }, refs,
      new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
        Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

    var errs = comp.GetDiagnostics()
      .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
      .Select(d => d.Id).ToList();
    _o.WriteLine("await a coro from async Task: " +
      (errs.Count == 0 ? "compiles clean" : string.Join(",", errs)));
    Assert.Empty(errs);
  }

  [Fact]
  public void AwaitingACoroFromAnOrdinaryAsyncMethodIsAnError()
  {
    Assert.Equal(new[] { DeferAnalyzer.FOREIGN_AWAIT }, Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async System.Threading.Tasks.Task Bad() { await Inner(); }"));
  }

  [Fact]
  public void AwaitingACoroFromACoroIsFine()
  {
    Assert.Empty(Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async Coro Ok() { await Inner(); }"));
  }

  //NOTE: a paral is a node too, and awaiting one outside a coro parks just the same
  [Fact]
  public void AwaitingAParalFromAnOrdinaryAsyncMethodIsAnError()
  {
    Assert.Equal(new[] { DeferAnalyzer.FOREIGN_AWAIT }, Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async System.Threading.Tasks.Task Bad() { await Paral.Any(Inner(), Inner()); }"));
  }

  //NOTE: the way an ordinary async method is supposed to do it
  [Fact]
  public void AwaitingThroughCorosAwaitIsFine()
  {
    Assert.Empty(Analyze(@"
  static async Coro Inner() { await Coro.Yield(); }
  static async System.Threading.Tasks.Task Ok(Coros c) { await c.Await(Inner()); }"));
  }

  [Fact]
  public void DeferRunsOnTheWayOut()
  {
    var log = new List<string>();
    {
      using var _ = new Defer(() => log.Add("out"));
      log.Add("in");
    }
    Assert.Equal(new[] { "in", "out" }, log);
  }

  // What a gameplay script looks like written this way - a tutorial step that shows a hint
  // until the player taps or the step times out, cleaning up whichever way it ends.
  static async Coro ShowHint(List<string> log)
  {
    Coro.Defer(() => log.Add("hide hint"));
    log.Add("show hint");
    //NOTE: never finishes on its own - whoever wins the paral ends it
    while(true)
      await Coro.Yield();
  }

  static async Coro WaitTap(List<string> log, int after)
  {
    for(int i = 0; i < after; ++i)
      await Coro.Yield();
    log.Add("tapped");
  }

  static async Coro Timeout(List<string> log, int frames)
  {
    for(int i = 0; i < frames; ++i)
      await Coro.Yield();
    log.Add("timed out");
  }

  static async Coro TutorialStep(List<string> log, int tap_at)
  {
    Coro.Defer(() => log.Add("step done"));

    await Paral.Any(
      ShowHint(log),
      WaitTap(log, tap_at),
      Timeout(log, 5));
  }

  //NOTE: whether a branch can be written where it stands, instead of being lifted into a
  //      method of its own - which is what BHL's paral block gives for free
  [Fact]
  public void AParalBranchCanBeWrittenInline()
  {
    var log = new List<string>();
    var fast = new int[1];

    Func<Coro> inline = async () =>
    {
      using var _ = new Defer(() => log.Add("inline cleanup"));
      log.Add("inline start");
      while(true)
        await Coro.Yield();
    };

    Drive(Paral.Any(Counts(2, fast), inline()));
    Assert.Equal(new[] { "inline start", "inline cleanup" }, log);
  }

  //NOTE: several in one body, which is the thing 'using var _' cannot do at all
  [Fact]
  public void SeveralDefersInOneCoroRunInReverse()
  {
    var log = new List<string>();
    var fast = new int[1];

    Func<Coro> body = async () =>
    {
      Coro.Defer(() => log.Add("first"));
      Coro.Defer(() => log.Add("second"));
      Coro.Defer(() => log.Add("third"));
      log.Add("body");
      while(true)
        await Coro.Yield();
    };

    Drive(Paral.Any(Counts(1, fast), body()));
    Assert.Equal(new[] { "body", "third", "second", "first" }, log);
  }

  [Fact]
  public void TutorialStepEndsOnWhicheverComesFirst()
  {
    var tapped = new List<string>();
    Drive(TutorialStep(tapped, 2));
    Assert.Equal(new[] { "show hint", "tapped", "hide hint", "step done" }, tapped);

    var timed_out = new List<string>();
    Drive(TutorialStep(timed_out, 99));
    Assert.Equal(new[] { "show hint", "timed out", "hide hint", "step done" }, timed_out);
  }

  //NOTE: the same loop as PerIteration, with the lambda capturing instead
  static async Coro BlockCapturing(List<string> log, int n)
  {
    for(int i = 0; i < n; ++i)
    {
      using(new Defer(() => log.Add("end")))
      {
        log.Add("start");
        await Coro.Yield();
      }
    }
  }

  static async Coro CapturingDefer(List<string> log, string tag)
  {
    Coro.Defer(() => log.Add(tag));
    await Coro.Yield();
  }

  static async Coro StatefulDefer(List<string> log)
  {
    Coro.Defer(log, static l => l.Add("x"));
    await Coro.Yield();
  }

  // Where a realistic script's allocations actually go. The shape is LM3VisCauldron's: a
  // coro with a defer reading locals assigned later, a paral of two branches written inline,
  // one of which has a defer of its own.
  

  static object _sink;
  static void Touch(object o) { _sink = o; }

  static async Coro ShapeFull(int[] n)
  {
    object tail = null, chip = null;
    Coro.Defer(() => { Touch(tail); Touch(chip); });
    await Paral.Any(
      Coro.Do(async () =>
      {
        Coro.Defer(() => Touch(chip));
        chip = n;
        await Coro.Yield();
      }),
      Coro.Do(async () => { while(true) { Touch(chip); await Coro.Yield(); } }));
  }

  static async Coro ShapeNoDefers(int[] n)
  {
    object chip = null;
    await Paral.Any(
      Coro.Do(async () => { chip = n; await Coro.Yield(); }),
      Coro.Do(async () => { while(true) { Touch(chip); await Coro.Yield(); } }));
  }

  static async Coro NamedShort(int[] n) { Touch(n); await Coro.Yield(); }
  static async Coro NamedForever() { while(true) await Coro.Yield(); }

  static async Coro ShapeNamedBranches(int[] n)
  {
    await Paral.Any(NamedShort(n), NamedForever());
  }

  static async Coro ShapeNoParal(int[] n)
  {
    await NamedShort(n);
  }

  //NOTE: both branches finish, so nothing is cancelled and nothing is thrown
  static async Coro ShapeParalAllNoCancel(int[] n)
  {
    await Paral.All(NamedShort(n), NamedShort(n));
  }

  [Fact]
  public void WhereTheAllocationsAre()
  {
    var n = new int[1];
    long full    = Bytes(() => Drive(ShapeFull(n)));
    long nodefer = Bytes(() => Drive(ShapeNoDefers(n)));
    long named   = Bytes(() => Drive(ShapeNamedBranches(n)));
    long noparal = Bytes(() => Drive(ShapeNoParal(n)));
    long nocancel = Bytes(() => Drive(ShapeParalAllNoCancel(n)));

    _o.WriteLine("one cauldron-shaped coro, bytes/run");
    _o.WriteLine($"  full (2 defers, 2 inline branches, paral)  {full,6}");
    _o.WriteLine($"  same without the defers                    {nodefer,6}");
    _o.WriteLine($"  branches as named methods, no defers       {named,6}");
    _o.WriteLine($"  no paral at all                            {noparal,6}");
    _o.WriteLine($"  -> defers        {full - nodefer,6}");
    _o.WriteLine($"  -> inline lambdas{nodefer - named,6}");
    _o.WriteLine($"  paral_all, both branches finish            {nocancel,6}");
    _o.WriteLine($"  -> defers        {full - nodefer,6}");
    _o.WriteLine($"  -> inline lambdas{nodefer - named,6}");
    _o.WriteLine($"  -> paral node+array {nocancel,6}");
    _o.WriteLine($"  -> cancelling a branch {named - noparal - nocancel,6}");
  }

  // LM3Egg_FlyToGoalVFXScript's shape: a defer over an object and an int, then three parals -
  // two that cancel a branch and one that lets both finish - with three multi statement
  // branches written inline. The stand in natives allocate nothing, so what is left is ours.
  static void Touch2(object o, int i) { _sink = o; _n = i; }
  static int _n;

  static async Coro Wait(int frames)
  {
    for(int i = 0; i < frames; ++i)
      await Coro.Yield();
  }

  static async Coro Gated(int[] gate)
  {
    while(gate[0] == 0)
      await Coro.Yield();
  }

  static async Coro EggFull(object vfx, int[] gate)
  {
    int sorting_order = 3;
    Coro.Defer(vfx, sorting_order, static (v, n) => Touch2(v, n));

    await Paral.Any(
      Coro.Do(gate, static async g => { while(g[0] == 0) await Coro.Yield(); }),
      Wait(2));

    await Paral.All(
      Wait(2),
      Coro.Do(vfx, static async v => { await Wait(1); Touch2(v, 0); Touch2(v, 1); }));

    await Paral.Any(
      Wait(2),
      Coro.Do(gate, static async g => { while(g[0] == 0) await Coro.Yield(); }));
  }

  static async Coro EggNoDefer(object vfx, int[] gate)
  {
    await Paral.Any(Coro.Do(async () => { while(gate[0] == 0) await Coro.Yield(); }), Wait(2));
    await Paral.All(
      Wait(2),
      Coro.Do(async () => { await Wait(1); Touch2(vfx, 0); Touch2(vfx, 1); }));
    await Paral.Any(Wait(2), Coro.Do(async () => { while(gate[0] == 0) await Coro.Yield(); }));
  }

  static async Coro Tail(object vfx) { await Wait(1); Touch2(vfx, 0); Touch2(vfx, 1); }

  static async Coro EggNamed(object vfx, int[] gate)
  {
    await Paral.Any(Gated(gate), Wait(2));
    await Paral.All(Wait(2), Tail(vfx));
    await Paral.Any(Wait(2), Gated(gate));
  }

  //NOTE: the same shape again, with every branch handed its state instead of capturing it -
  //      so each lambda is a static the compiler built once
  static async Coro EggStaticLambdas(object vfx, int[] gate)
  {
    await Paral.All(Coro.Do(static async () => { await Wait(1); }), Wait(2));

    await Paral.All(
      Wait(2),
      Coro.Do(vfx, static async v => { await Wait(1); Touch2(v, 0); Touch2(v, 1); }));

    await Paral.All(Wait(2), Coro.Do(static async () => { await Wait(1); }));
  }

  //NOTE: the converted shape exactly - defer, three inline branches, three parals - but
  //      every branch finishes, so nothing is ever cancelled
  static async Coro EggFullNoCancel(object vfx, int[] gate)
  {
    int sorting_order = 3;
    Coro.Defer(() => Touch2(vfx, sorting_order));

    await Paral.All(Coro.Do(async () => { await Wait(1); }), Wait(2));

    await Paral.All(
      Wait(2),
      Coro.Do(async () => { await Wait(1); Touch2(vfx, 0); Touch2(vfx, 1); }));

    await Paral.All(Wait(2), Coro.Do(async () => { await Wait(1); }));
  }

  //NOTE: the same three parals with nothing to cancel
  static async Coro EggNoCancel(object vfx, int[] gate)
  {
    await Paral.All(Wait(1), Wait(2));
    await Paral.All(Wait(2), Tail(vfx));
    await Paral.All(Wait(1), Wait(2));
  }

  [Fact]
  public void EggShapeAllocations()
  {
    var vfx = new object();
    var gate = new int[1];

    long full     = Bytes(() => Drive(EggFull(vfx, gate)));
    long nodefer  = Bytes(() => Drive(EggNoDefer(vfx, gate)));
    long named    = Bytes(() => Drive(EggNamed(vfx, gate)));
    long nocancel = Bytes(() => Drive(EggNoCancel(vfx, gate)));
    long fullnocancel = Bytes(() => Drive(EggFullNoCancel(vfx, gate)));
    long statics = Bytes(() => Drive(EggStaticLambdas(vfx, gate)));

    _o.WriteLine("LM3Egg_FlyToGoalVFXScript shape, bytes per call");
    _o.WriteLine($"  as converted, state handed to everything   {full,6}");
    _o.WriteLine($"  without the defer                          {nodefer,6}");
    _o.WriteLine($"  branches as named methods                  {named,6}");
    _o.WriteLine($"  three parals, nothing cancelled            {nocancel,6}");
    _o.WriteLine($"    defer (object + int, captured)           {full - nodefer,6}");
    _o.WriteLine($"    three inline branches                    {nodefer - named,6}");
    _o.WriteLine($"    two cancelled branches                   {named - nocancel,6}");
    _o.WriteLine($"    three paral nodes and arrays             {nocancel,6}");
    //NOTE: the mechanism, on its own - a cached exception instance thrown and caught
    long bare_throw = Bytes(() =>
    {
      try { throw Cancelled.Instance; }
      catch(Cancelled) {}
    });
    _o.WriteLine($"  one throw/catch of the cached instance     {bare_throw,6}");
    _o.WriteLine($"  same shape with nothing cancelled          {fullnocancel,6}");
    _o.WriteLine($"  no cancel, branches handed their state     {statics,6}");
    _o.WriteLine($"    what the two cancellations cost          {full - fullnocancel,6}");
  }

  //NOTE: a chain of coros each awaiting the next, the innermost parked forever. Cancelling
  //      the head has to resume and throw at every level, so the cost should track the depth
  static async Coro Deep(int n, int[] gate)
  {
    if(n == 0)
    {
      while(gate[0] == 0)
        await Coro.Yield();
      return;
    }
    await Deep(n - 1, gate);
  }

  [Fact]
  public void CancellationCostTracksTheDepthUnwound()
  {
    var gate = new int[1];
    _o.WriteLine("cancelling one branch, by how deep it was parked");
    long prev = 0;
    foreach(int depth in new[] { 0, 1, 2, 4, 8 })
    {
      int d = depth;
      long bytes = Bytes(() => Drive(Paral.Any(Wait(1), Deep(d, gate))));
      _o.WriteLine($"  depth {d,2}  {bytes,6} bytes   {(d == 0 ? 0 : bytes - prev),6} more");
      prev = bytes;
    }
  }

  //NOTE: run with -v detailed to see the numbers, the asserts only guard correctness
  [Fact]
  public void Perf()
  {
    const int N = 20;
    const int FIBERS = 500;
    const int FRAMES = 4;

    Drive(FibCoro(N));
    Assert.Equal(6765, _res);

    double fib_ms = Time(() => { Drive(FibCoro(N)); }, 200);
    long fib_bytes = Bytes(() => { Drive(FibCoro(N)); });

    //NOTE: the branch array and the paral node are the caller's, allocated once - what is
    //      being measured is what running 500 fibers costs, not what holding them does
    var seen = new int[1];
    var kids = new Node[FIBERS];
    Action run = () =>
    {
      for(int i = 0; i < FIBERS; ++i)
        kids[i] = Counts(FRAMES, seen);
      //NOTE: the paral itself comes from the pool now, the array is the caller's
      Drive(Paral.All(kids));
    };
    double fibers_ms = Time(run, 2000);
    long fibers_bytes = Bytes(run);

    //NOTE: what a defer costs. The capturing one has to be a real method capturing its own
    //      arguments - a lambda inside a lambda closes over a display class that already
    //      exists, and the compiler caches it there, which measures nothing
    var log = new List<string>();
    long closure_bytes = Bytes(() => { log.Clear(); Drive(CapturingDefer(log, "x")); });
    long stateful_bytes = Bytes(() => { log.Clear(); Drive(StatefulDefer(log)); });
    long block_cap_bytes = Bytes(() => { log.Clear(); Drive(BlockCapturing(log, 3)); });
    long block_st_bytes = Bytes(() => { log.Clear(); Drive(PerIteration(log, 3)); });

    _o.WriteLine($"C# async, driven by hand");
    _o.WriteLine($"  defer, capturing  {closure_bytes,8} bytes/run");
    _o.WriteLine($"  defer, by state   {stateful_bytes,8} bytes/run");
    _o.WriteLine($"  block x3, capturing {block_cap_bytes,6} bytes/run");
    _o.WriteLine($"  block x3, by state  {block_st_bytes,6} bytes/run");
    _o.WriteLine($"  fib({N}) coro      {fib_ms * 1000,8:F1} us   {fib_bytes,8} bytes/run");
    _o.WriteLine($"  {FIBERS} fibers x {FRAMES}  {fibers_ms * 1000,8:F1} us   {fibers_bytes,8} bytes/run" +
      $"   {fibers_ms * 1000 / FRAMES,6:F1} us/frame");
  }

  const int WARMUP_MS = 300;

  static double Time(Action a, int iters)
  {
    var warm = Stopwatch.StartNew();
    while(warm.ElapsedMilliseconds < WARMUP_MS)
      for(int i = 0; i < iters; ++i) a();

    var sw = Stopwatch.StartNew();
    for(int i = 0; i < iters; ++i) a();
    sw.Stop();
    return sw.Elapsed.TotalMilliseconds / iters;
  }

  //NOTE: every distinct async method has a pool of its own, keyed on its state machine type,
  //      and a nested shape rents several at once - two warmup passes do not fill them all,
  //      which reads as allocation that a steady state would not pay
  static long Bytes(Action a)
  {
    const int WARM = 100;
    const int N = 50;
    for(int i = 0; i < WARM; ++i)
      a();

    long before = GC.GetAllocatedBytesForCurrentThread();
    for(int i = 0; i < N; ++i)
      a();
    return (GC.GetAllocatedBytesForCurrentThread() - before) / N;
  }
}
