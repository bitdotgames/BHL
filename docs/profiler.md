# Profiler

The VM reports what it runs to `VM.profiler`: script functions, native calls and
ticks of native coroutines. It is compiled in only with the `BHL_PROFILER`
define, so a build without it pays nothing. Nothing defines it by default: a
Unity project adds it to its scripting defines, a .NET build passes
`-p:BhlProfiler=true` to `bhl_front`.

## Time per function

`ProfilerStats` collects self time, inclusive time and call counts:

```csharp
var stats = new ProfilerStats();
vm.profiler = stats;
// ... play ...
Debug.Log(stats.Dump());   // top 50 by self time
stats.Reset();
```

```
       0.009 ms  bhl total
       0.048 ms  native total
       0.006 ms  coro total
     self ms      incl ms       max ms      calls    resumes  kind    name
       0.048        0.048        0.041          3          0  native  $yield
       0.006        0.062        0.049          1          1  bhl     test
       0.005        0.056        0.047          2          0  coro    ParalBlock
```

- The **total** lines sum self time per kind over everything collected, not
  only the listed rows.
- **self** excludes everything called from the function, **incl** includes it.
- **max** is the longest single sample, inclusive: one call of a native, or
  one tick's worth of a script function. It is what a hitch looks like.
- **resumes** counts the ticks a suspended function was picked up again; the
  time it spends suspended is not counted.
- **kind** is `bhl` for a script function, `native` for a native call and
  `coro` for a native coroutine, listed under its C# type with every tick
  counted as a call.
- A lambda is listed as `lambda@<module>.bhl:<line>`.
- A recursive function has its inclusive time counted once per level.

One `ProfilerStats` serves one VM and is not thread safe.

## Totals: the VM against native code

`ProfilerTotals` answers one question - how much of the time is the VM itself
and how much is the native code it calls. It keeps no per-function table, only
a timestamp per event, so it distorts the numbers far less than `ProfilerStats`:

```csharp
var totals = new ProfilerTotals();
vm.profiler = totals;
// ... play ...
Debug.Log(totals.Dump());
```

```
      41.200 ms  vm (script functions, paral blocks)
     578.100 ms  native calls
       9.300 ms  native coroutines
       6.100 ms  spent measuring 250000 events, most of it counted as vm
```

The last line is the profiler's own cost, estimated from a calibration loop:
the VM's real share lies between `vm` minus that line and `vm`.

## Unity Profiler

`IProfiler` is two methods (`kind` tells a script function from a native call
or a coroutine tick), so scripts can show up in the Unity Profiler
timeline next to everything else:

```csharp
class UnityBhlProfiler : IProfiler
{
  public void Begin(string name, ProfilerSample kind) => UnityEngine.Profiling.Profiler.BeginSample(name);
  public void End() => UnityEngine.Profiling.Profiler.EndSample();
}

vm.profiler = new UnityBhlProfiler();
```

Samples are closed when a fiber suspends and reopened when it resumes, so every
`Begin` has its `End` within the same `VM.Tick()`.
