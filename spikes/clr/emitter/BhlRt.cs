using System;
using System.Collections.Generic;

namespace bhl.spike.clr
{

// What generated coroutine code runs against. The lowerings here are the ones the probes in
// tests/test_clr_spike.cs established against the VM.
public static class BhlRt
{
  public struct Tick {}

  //NOTE: an IEnumerator can't hand a value back to its caller, so a coro func takes one of
  //      these and the caller reads it afterwards
  public class Ret
  {
    public double val;

    //NOTE: a call site rents one per call and returns it once the value is read, so a steady
    //      state coro allocates only its iterators - [ThreadStatic] since a VM runs on one thread
    [ThreadStatic]
    static Stack<Ret> _pool;

    public static Ret Get()
    {
      var p = _pool ?? (_pool = new Stack<Ret>());
      return p.Count > 0 ? p.Pop() : new Ret();
    }

    //NOTE: reads the value and returns the Ret in one expression, so the call site needs no
    //      local for it - a local would be hoisted into the iterator and cost more than the Ret
    public static double Take(Ret r)
    {
      double v = r.val;
      r.val = 0;
      (_pool ?? (_pool = new Stack<Ret>())).Push(r);
      return v;
    }
  }

  //NOTE: what a generated state machine derives from - it's an IEnumerator<Tick> so it drops
  //      into the same call sites and Paral() as a compiler generated iterator does
  public abstract class Coro : IEnumerator<Tick>
  {
    public Tick Current { get { return default(Tick); } }
    object System.Collections.IEnumerator.Current { get { return default(Tick); } }
    public void Reset() { throw new NotSupportedException(); }
    public abstract bool MoveNext();
    public abstract void Dispose();
  }

  //NOTE: the free list head for one generated state machine class. It lives here rather than
  //      as a static of the generated class because a [ThreadStatic] in the dynamically loaded
  //      assembly measured ~2.5x slower to reach
  public static class CoroPool<T> where T : Coro
  {
    [ThreadStatic]
    public static T head;
  }

  //NOTE: steps each branch once per tick, ends when one of them does, disposes the rest -
  //      disposing runs their pending finally blocks, which is how a cancelled branch still
  //      runs its defers
  public static IEnumerator<Tick> Paral(params IEnumerator<Tick>[] branches)
  {
    try
    {
      while(true)
      {
        for(int i = 0; i < branches.Length; ++i)
          if(!branches[i].MoveNext())
            yield break;

        yield return default(Tick);
      }
    }
    finally
    {
      for(int i = 0; i < branches.Length; ++i)
        branches[i].Dispose();
    }
  }

  //NOTE: waits for all of them instead of the first
  public static IEnumerator<Tick> ParalAll(params IEnumerator<Tick>[] branches)
  {
    var alive = new bool[branches.Length];
    for(int i = 0; i < alive.Length; ++i)
      alive[i] = true;

    try
    {
      while(true)
      {
        int running = 0;
        for(int i = 0; i < branches.Length; ++i)
        {
          if(!alive[i])
            continue;

          if(branches[i].MoveNext())
            ++running;
          else
            alive[i] = false;
        }

        if(running == 0)
          yield break;

        yield return default(Tick);
      }
    }
    finally
    {
      for(int i = 0; i < branches.Length; ++i)
        branches[i].Dispose();
    }
  }

  //NOTE: drives a top level coro to completion, the way the VM ticks a fiber
  public static double Run(IEnumerator<Tick> co, Ret ret)
  {
    while(co.MoveNext())
    {}
    co.Dispose();
    return ret == null ? 0 : ret.val;
  }
}

}
