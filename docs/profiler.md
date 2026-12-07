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
     self ms      incl ms      calls    resumes  name
       0.048        0.048          3          0  $yield
       0.006        0.062          1          1  test
       0.005        0.056          2          0  ParalBlock
```

- **self** excludes everything called from the function, **incl** includes it.
- **resumes** counts the ticks a suspended function was picked up again; the
  time it spends suspended is not counted.
- A coroutine is listed under its C# type and every tick is a call.
- A lambda is listed as `lambda@<module>.bhl:<line>`.
- A recursive function has its inclusive time counted once per level.

One `ProfilerStats` serves one VM and is not thread safe.

## Unity Profiler

`IProfiler` is two methods, so scripts can show up in the Unity Profiler
timeline next to everything else:

```csharp
class UnityBhlProfiler : IProfiler
{
  public void Begin(string name, bool resumed) => UnityEngine.Profiling.Profiler.BeginSample(name);
  public void End() => UnityEngine.Profiling.Profiler.EndSample();
}

vm.profiler = new UnityBhlProfiler();
```

Samples are closed when a fiber suspends and reopened when it resumes, so every
`Begin` has its `End` within the same `VM.Tick()`.
