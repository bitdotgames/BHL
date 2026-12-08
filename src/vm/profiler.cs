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
    //the longest single sample
    public long max;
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
    if(dt > s.entry.max)
      s.entry.max = dt;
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

    //over every entry, not only the listed ones
    var totals = new long[3];
    foreach(var e in entries.Values)
      totals[KindIdx(e.kind)] += e.self;

    var sb = new System.Text.StringBuilder();
    for(int i = 0; i < totals.Length; ++i)
      sb.Append(Ms(totals[i])).Append(" ms  ").Append(kind_names[i]).Append(" total\n");

    sb.Append("     self ms      incl ms       max ms      calls    resumes  kind    name\n");
    for(int i = 0; i < names.Count && i < top; ++i)
    {
      var e = entries[names[i]];
      sb.Append(Ms(e.self)).Append(' ').Append(Ms(e.incl)).Append(' ').Append(Ms(e.max)).Append(' ')
        .Append(e.calls.ToString().PadLeft(10)).Append(' ')
        .Append(e.resumes.ToString().PadLeft(10)).Append("  ")
        .Append(kind_names[KindIdx(e.kind)].PadRight(8))
        .Append(names[i].Item1).Append('\n');
    }
    return sb.ToString();
  }

  static readonly string[] kind_names = { "bhl", "native", "coro" };

  static int KindIdx(ProfilerSample kind)
  {
    return kind == ProfilerSample.Func ? 0 : kind == ProfilerSample.Native ? 1 : 2;
  }

  static string Ms(long ticks)
  {
    return (ticks * 1000.0 / Stopwatch.Frequency)
      .ToString("F3", System.Globalization.CultureInfo.InvariantCulture).PadLeft(12);
  }
}

//Where the time goes in total: the VM itself, native calls, native coroutines.
//One timestamp per event and no per-name table, so it distorts far less than ProfilerStats
public class ProfilerTotals : IProfiler
{
  const int VM = 0;
  const int NATIVE = 1;
  const int CORO = 2;

  long[] self = new long[3];
  long events;
  byte[] stack = new byte[64];
  int depth;
  long last;

  static double event_cost;

  public void Begin(string name, ProfilerSample kind)
  {
    long now = Stopwatch.GetTimestamp();
    if(depth > 0)
      self[stack[depth - 1]] += now - last;
    last = now;
    ++events;

    if(depth == stack.Length)
      Array.Resize(ref stack, depth << 1);
    stack[depth++] = (byte)(
      kind == ProfilerSample.Native ? NATIVE :
      //paral blocks are the VM's own scheduling
      kind == ProfilerSample.Coroutine && name != "ParalBlock" && name != "ParalAllBlock" ? CORO :
      VM);
  }

  public void End()
  {
    long now = Stopwatch.GetTimestamp();
    self[stack[--depth]] += now - last;
    last = now;
    ++events;
  }

  public void Reset()
  {
    Array.Clear(self, 0, self.Length);
    events = 0;
  }

  //ticks one Begin or End takes, measured once
  static double EventCost()
  {
    if(event_cost == 0)
    {
      const int N = 200000;
      var p = new ProfilerTotals();
      long start = Stopwatch.GetTimestamp();
      for(int i = 0; i < N; ++i)
      {
        p.Begin("", ProfilerSample.Func);
        p.End();
      }
      event_cost = (Stopwatch.GetTimestamp() - start) / (2.0 * N);
    }
    return event_cost;
  }

  public string Dump()
  {
    var sb = new System.Text.StringBuilder();
    sb.Append(Ms(self[VM])).Append(" ms  vm (script functions, paral blocks)\n");
    sb.Append(Ms(self[NATIVE])).Append(" ms  native calls\n");
    sb.Append(Ms(self[CORO])).Append(" ms  native coroutines\n");
    sb.Append(Ms(events * EventCost())).Append(" ms  spent measuring ").Append(events)
      .Append(" events, most of it counted as vm\n");
    return sb.ToString();
  }

  static string Ms(double ticks)
  {
    return (ticks * 1000.0 / Stopwatch.Frequency)
      .ToString("F3", System.Globalization.CultureInfo.InvariantCulture).PadLeft(12);
  }
}

}
