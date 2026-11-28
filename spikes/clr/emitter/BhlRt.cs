using System;
using System.Collections.Generic;

namespace bhl.spike.clr
{

// What generated coroutine code runs against. The lowerings here are the ones the probes in
// tests/test_clr_spike.cs established against the VM.
public static class BhlRt
{
  public struct Tick {}

  //NOTE: how a top level coro hands its value back to whoever ticked it - between two frames
  //      the result is read straight off the callee, see Coro.__val
  public class Ret
  {
    public double val;

  }

  //NOTE: what a generated state machine derives from - it's an IEnumerator<Tick> so it drops
  //      into the same drive loops wherever one is stepped
  public abstract class Coro : IEnumerator<Tick>
  {
    //NOTE: the result lives on the frame. It's here rather than on the generated class so a
    //      caller holding a Coro - a virtual or interface coro method - can still read it
    public double __val;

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
