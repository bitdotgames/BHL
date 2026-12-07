using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace bhl
{

//Set as VM.profiler, called only in a build with BHL_PROFILER. Samples nest and are closed
//when a fiber suspends, so every Begin has its End within the same tick
public interface IProfiler
{
  //name: a script function, a native function or a ticked coroutine's type;
  //resumed: a script function carried over from an earlier tick rather than called
  void Begin(string name, bool resumed);
  void End();
}

//Time and call counts per name; one per VM, not thread safe.
//A recursive function has its inclusive time counted once per level
public class ProfilerStats : IProfiler
{
  class Entry
  {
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

  Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
  Sample[] stack = new Sample[64];
  int depth;

  public void Begin(string name, bool resumed)
  {
    if(!entries.TryGetValue(name, out var e))
      entries[name] = e = new Entry();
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
    var names = new List<string>(entries.Keys);
    names.Sort((a, b) => entries[b].self.CompareTo(entries[a].self));

    var sb = new System.Text.StringBuilder();
    sb.Append("     self ms      incl ms      calls    resumes  name\n");
    for(int i = 0; i < names.Count && i < top; ++i)
    {
      var e = entries[names[i]];
      sb.Append(Ms(e.self)).Append(' ').Append(Ms(e.incl)).Append(' ')
        .Append(e.calls.ToString().PadLeft(10)).Append(' ')
        .Append(e.resumes.ToString().PadLeft(10)).Append("  ")
        .Append(names[i]).Append('\n');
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
