using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace bhl
{

//Set as VM.profiler, called only in a build with BHL_PROFILER. Samples nest and are closed
//when a fiber suspends, so every Begin has its End within the same tick
public enum ProfilerSample
{
  //a script function was called
  Func,
  //a script function carried over from an earlier tick
  FuncResumed,
  //a native function was called
  Native,
  //a native coroutine was ticked, the name is its C# type
  Coroutine
}

public interface IProfiler
{
  void Begin(string name, ProfilerSample kind);
  void End();
}

//Time and call counts per name; one per VM, not thread safe.
//A recursive function has its inclusive time counted once per level
public class ProfilerStats : IProfiler
{
  class Entry
  {
    public ProfilerSample kind;
    public long calls;
    public long resumes;
    public long incl;
    public long self;
  }

  struct Sample
  {
    public Entry entry;
    public long start;
    public long child;
  }

  //NOTE: a script function and a native one may share a name
  Dictionary<(string, bool), Entry> entries = new Dictionary<(string, bool), Entry>();
  Sample[] stack = new Sample[64];
  int depth;

  public void Begin(string name, ProfilerSample kind)
  {
    bool resumed = kind == ProfilerSample.FuncResumed;
    var key = (name, kind == ProfilerSample.Func || resumed);
    if(!entries.TryGetValue(key, out var e))
      entries[key] = e = new Entry() { kind = resumed ? ProfilerSample.Func : kind };
    if(resumed)
      ++e.resumes;
    else
      ++e.calls;

    if(depth == stack.Length)
      Array.Resize(ref stack, depth << 1);
    ref var s = ref stack[depth++];
    s.entry = e;
    s.child = 0;
    s.start = Stopwatch.GetTimestamp();
  }

  public void End()
  {
    long now = Stopwatch.GetTimestamp();
    ref var s = ref stack[--depth];
    long dt = now - s.start;
    s.entry.incl += dt;
    s.entry.self += dt - s.child;
    s.entry = null;
    if(depth > 0)
      stack[depth - 1].child += dt;
  }

  public void Reset()
  {
    entries.Clear();
  }

  public string Dump(int top = 50)
  {
    var names = new List<(string, bool)>(entries.Keys);
    names.Sort((a, b) => entries[b].self.CompareTo(entries[a].self));

    var sb = new System.Text.StringBuilder();
    sb.Append("     self ms      incl ms      calls    resumes  kind    name\n");
    for(int i = 0; i < names.Count && i < top; ++i)
    {
      var e = entries[names[i]];
      sb.Append(Ms(e.self)).Append(' ').Append(Ms(e.incl)).Append(' ')
        .Append(e.calls.ToString().PadLeft(10)).Append(' ')
        .Append(e.resumes.ToString().PadLeft(10)).Append("  ")
        .Append(e.kind == ProfilerSample.Func ? "bhl     " : e.kind == ProfilerSample.Native ? "native  " : "coro    ")
        .Append(names[i].Item1).Append('\n');
    }
    return sb.ToString();
  }

  static string Ms(long ticks)
  {
    return (ticks * 1000.0 / Stopwatch.Frequency)
      .ToString("F3", System.Globalization.CultureInfo.InvariantCulture).PadLeft(12);
  }
}

}
