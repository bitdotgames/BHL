using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl.spike.csharp
{

// What BHL's semantics look like written in plain C#, with no language of our own and no
// source generator. The bet being tested: 'coro func' is 'async', 'yield' is 'await', and
// paral/defer are library calls - so the C# compiler writes the state machine the emitter
// writes today, and all that's left is a driver with BHL's stepping rules.
//
// The rules that make it BHL rather than Task: one thread, a parent ticks its children, a
// tick is a frame, and paral cancels the branches that lost.

//NOTE: an awaiter that parks its caller on something rather than scheduling a continuation -
//      the parent is the scheduler here, so there is nothing to schedule
public interface IParkable
{
  void Park(Coro c);
}

//NOTE: thrown into a cancelled coro at the point it was parked, so the finally blocks the
//      compiler wrote for 'using'/'defer' run on the way out. Abandoning the state machine
//      instead would skip every one of them
public sealed class Cancelled : Exception
{
  public static readonly Cancelled Instance = new Cancelled();
  Cancelled() : base("coro cancelled") {}
}

public abstract class Node
{
  //NOTE: true while it still has work - the same shape as the emitter's MoveNext
  public abstract bool Tick();
  public abstract bool Done { get; }

  //NOTE: bumped when the node goes back to the pool - a handle taken before that names a
  //      node which no longer exists, and must not reach whoever holds it next
  internal int gen;
  public virtual void Release() {}
  public virtual void Cancel() {}

  public NodeAwaiter GetAwaiter() { return new NodeAwaiter(this); }
}

public readonly struct NodeAwaiter : INotifyCompletion, IParkable
{
  readonly Node _node;
  public NodeAwaiter(Node n) { _node = n; }

  //NOTE: a coro that ran to the end without yielding is already done when it is awaited, and
  //      awaiting it must not cost a frame - BHL doesn't charge one either
  public bool IsCompleted { get { return _node.Done; } }

  public void GetResult()
  {
    Coro.ThrowIfCancelled();
    if(_node.Done)
      _node.Release();
  }
  public void OnCompleted(Action _) {}
  public void Park(Coro c) { c.AwaitNode(_node); }
}

//NOTE: 'yield' with nothing to wait for - one frame
public readonly struct YieldAwaitable
{
  public YieldAwaiter GetAwaiter() { return default(YieldAwaiter); }
}

public readonly struct YieldAwaiter : INotifyCompletion, IParkable
{
  public bool IsCompleted { get { return false; } }
  public void GetResult() { Coro.ThrowIfCancelled(); }
  public void OnCompleted(Action _) {}
  public void Park(Coro c) { c.Suspend(); }
}

//NOTE: the compiler's state machine is a struct; storing it as IAsyncStateMachine boxes it
//      once per call. Keeping it in a runner generic over its own type keeps it typed, and
//      the runner pools per type - which is what the emitter's CoroPool<T> does by hand
public interface IRunner
{
  void MoveNext();
  void Return();
}

public sealed class Runner<TSM> : IRunner where TSM : IAsyncStateMachine
{
  [ThreadStatic] static Runner<TSM> _free;
  Runner<TSM> _next;
  TSM _sm;

  public static IRunner Rent(ref TSM sm)
  {
    var r = _free;
    if(r == null)
      r = new Runner<TSM>();
    else
    {
      _free = r._next;
      r._next = null;
    }
    r._sm = sm;
    return r;
  }

  public void MoveNext() { _sm.MoveNext(); }

  public void Return()
  {
    _sm = default(TSM);
    _next = _free;
    _free = this;
  }
}

[AsyncMethodBuilder(typeof(CoroBuilder))]
public sealed class Coro : Node
{
  internal IRunner runner;

  //NOTE: what Coro.Defer registered, run in reverse when this one ends - however it ends.
  //      The list is kept across pool trips so a steady state allocates nothing for it
  List<DeferEntry> _defers;

  //NOTE: state and action apart, so the action can be a lambda that captures nothing - one
  //      the compiler caches in a static field. A capturing lambda is an allocation per
  //      defer, which BHL's own defer (a struct in a pre-sized array) never pays
  internal struct DeferEntry
  {
    public object state;
    public object state2;
    //NOTE: a slot of its own rather than a third object - an int in an object field boxes,
    //      which is the allocation these forms exist to avoid
    public int num;
    public object act;
    public Invoke invoke;
  }

  internal delegate void Invoke(object s, object s2, int n, object act);

  //NOTE: one per state type, built once - what lets a typed action be stored untyped
  static class Call<T>
  {
    public static readonly Invoke Fn = (s, _, _, a) => ((Action<T>)a)((T)s);
  }

  //NOTE: the pair that keeps coming up - an object and a number belonging to it
  static class CallNum<T>
  {
    public static readonly Invoke Fn = (s, _, n, a) => ((Action<T, int>)a)((T)s, n);
  }

  //NOTE: two, because 'the object and the thing it needs' is the common pair and a tuple
  //      would be a value type - which boxes, which is the allocation being avoided
  static class Call<T1, T2>
  {
    public static readonly Invoke Fn = (s, s2, _, a) => ((Action<T1, T2>)a)((T1)s, (T2)s2);
  }

  //NOTE: which coro is being stepped, so Defer knows where to register. One driver, one
  //      thread - a plain static read is a couple of nanoseconds on a path that resumes
  internal static Coro current;
  internal Node awaiting;
  internal bool suspend;
  internal bool done;
  internal bool cancelled;
  //NOTE: a node can be handed back twice - the parent releases it when its tick says it is
  //      finished, and the awaiter releases one that finished without ever parking. Landing
  //      in the free list twice means Rent returns the same object to two callers
  bool _pooled;
  internal Exception error;

  //NOTE: set only while a cancelled coro is being resumed, so the awaiter it parked on knows
  //      to throw instead of returning. A flag rather than the coro itself: every resume on
  //      the normal path reads it, and that path is the one that has to stay cheap
  //shortcut: awaiting inside a defer while unwinding would see a stale flag - BHL has no
  //          such shape either, revisit if one appears
  static bool _cancelling;

  internal static void ThrowIfCancelled()
  {
    if(_cancelling)
      throw Cancelled.Instance;
  }

  [ThreadStatic] static Coro _free;
  Coro _next;

  internal static Coro Rent()
  {
    var c = _free;
    if(c == null)
      return new Coro();
    _free = c._next;
    c._next = null;
    c.awaiting = null;
    c.suspend = false;
    c.done = false;
    c.cancelled = false;
    c._pooled = false;
    c.error = null;
    return c;
  }

  public override void Release()
  {
    if(!done || _pooled)
      return;
    _pooled = true;
    ++gen;
    if(runner != null)
    {
      runner.Return();
      runner = null;
    }
    _next = _free;
    _free = this;
  }

  public override bool Done { get { return done; } }

  //NOTE: 'defer' without a block or a name - it belongs to the coro, not to a C# scope, so
  //      several in one body are fine where two 'using var _' would not even compile
  public static void Defer(Action a)
  {
    Add(new DeferEntry() { act = a });
  }

  //NOTE: the allocation-free form - 'Coro.Defer(ui, static x => x.Hide())' captures nothing,
  //      so the lambda is a static the compiler made once
  public static void Defer<T>(T state, Action<T> act) where T : class
  {
    Add(new DeferEntry() { state = state, act = act, invoke = Call<T>.Fn });
  }

  //NOTE: 'Coro.Defer(vfx, sorting_order, static (v, n) => ..)' - the number rides in a slot
  //      of its own, so it stays off the heap where a second type argument could not
  public static void Defer<T>(T state, int n, Action<T, int> act) where T : class
  {
    Add(new DeferEntry() { state = state, num = n, act = act, invoke = CallNum<T>.Fn });
  }

  public static void Defer<T1, T2>(T1 a, T2 b, Action<T1, T2> act)
    where T1 : class where T2 : class
  {
    Add(new DeferEntry() { state = a, state2 = b, act = act, invoke = Call<T1, T2>.Fn });
  }

  static void Add(DeferEntry e)
  {
    var c = current;
    if(c == null)
      throw new InvalidOperationException("Coro.Defer outside a coro");
    if(c._defers == null)
      c._defers = new List<DeferEntry>();
    c._defers.Add(e);
  }

  void Throw()
  {
    if(error == null)
      return;
    var e = error;
    error = null;
    throw e;
  }

  internal void RunDefers()
  {
    if(_defers == null || _defers.Count == 0)
      return;
    for(int i = _defers.Count; i-- > 0;)
    {
      var e = _defers[i];
      if(e.invoke != null)
        e.invoke(e.state, e.state2, e.num, e.act);
      else
        ((Action)e.act)();
    }
    _defers.Clear();
  }

  internal void AwaitNode(Node n) { awaiting = n; }
  internal void Suspend() { suspend = true; }

  public override bool Tick()
  {
    //NOTE: a coro that threw before it ever suspended is done on arrival - reporting that
    //      only on a step it never gets would lose the exception entirely
    if(done)
    {
      Throw();
      return false;
    }

    //NOTE: a bare yield costs the frame it was reached in, so the resume is the next tick
    if(suspend)
      suspend = false;
    else if(awaiting != null)
    {
      if(awaiting.Tick())
        return true;
      var fin = awaiting;
      awaiting = null;
      fin.Release();
    }
    Step();

    if(done)
      Throw();
    return !done;
  }

  //shortcut: no try/finally around the marker - an exception out of MoveNext leaves it stale,
  //          and the next Step overwrites it. The builder catches inside the body, so the only
  //          way out is a throw the driver is unwinding from anyway
  internal void Step()
  {
    var prev = current;
    current = this;
    runner.MoveNext();
    current = prev;
  }

  //NOTE: a branch paral dropped. The child goes first so its defers run innermost first,
  //      then this one is resumed to throw at the point it was parked
  public override void Cancel()
  {
    if(done)
      return;

    if(awaiting != null)
    {
      awaiting.Cancel();
      awaiting.Release();
      awaiting = null;
    }

    cancelled = true;
    if(runner != null)
    {
      bool prev = _cancelling;
      _cancelling = true;
      try { Step(); }
      finally { _cancelling = prev; }
    }
    RunDefers();
    done = true;
  }

  public static YieldAwaitable Yield() { return default(YieldAwaitable); }

  // A paral branch that needs statements of its own has to be an expression, and a lambda is
  // the only one C# offers. A capturing lambda is a display class plus a delegate every call;
  // handed its state instead it captures nothing, so the compiler caches the delegate once.
  //
  //NOTE: unlike Defer there is no constraint and no boxing here - the state is passed straight
  //      to the delegate rather than stored, so a value type rides as well as a reference
  //NOTE: the other direction - a coro waiting on something that is not one. A UniTask, a
  //      Task, an AsyncOperation: anything that can say whether it is finished yet
  public static Node Until(Func<bool> done) { return new UntilNode(done); }

  public static Coro Do(Func<Coro> f) { return f(); }
  public static Coro Do<T>(T s, Func<T, Coro> f) { return f(s); }
  public static Coro Do<T1, T2>(T1 a, T2 b, Func<T1, T2, Coro> f) { return f(a, b); }
  public static Coro Do<T1, T2, T3>(T1 a, T2 b, T3 c, Func<T1, T2, T3, Coro> f)
  {
    return f(a, b, c);
  }
}

//NOTE: polled rather than subscribed, so it needs nothing of whatever it is waiting on
sealed class UntilNode : Node
{
  readonly Func<bool> _done;
  bool _finished;

  public UntilNode(Func<bool> done) { _done = done; }

  public override bool Done { get { return _finished; } }

  public override bool Tick()
  {
    if(_finished || _done())
    {
      _finished = true;
      return false;
    }
    return true;
  }

  public override void Cancel() { _finished = true; }
}

public struct CoroBuilder
{
  Coro _coro;

  public static CoroBuilder Create() { return new CoroBuilder() { _coro = Coro.Rent() }; }

  public Coro Task { get { return _coro; } }

  //NOTE: BHL runs a coro up to its first yield at the call, which is what the compiler does
  //      here anyway
  public void Start<TSM>(ref TSM sm) where TSM : IAsyncStateMachine
  {
    //NOTE: the runner holds the state machine, so stepping it steps the stored one - driving
    //      the local would leave the stored copy at state zero and run the first step twice.
    //      Through Step like every other resume, so Coro.Defer works before the first yield
    _coro.runner = Runner<TSM>.Rent(ref sm);
    _coro.Step();
  }

  public void SetStateMachine(IAsyncStateMachine sm) {}
  public void SetResult() { _coro.RunDefers(); _coro.done = true; }
  //NOTE: a cancellation is how the coro was told to stop, not a failure to report
  public void SetException(Exception e)
  {
    if(!(e is Cancelled))
      _coro.error = e;
    _coro.RunDefers();
    _coro.done = true;
  }

  //NOTE: constrained to our own awaiters rather than INotifyCompletion - nothing else is
  //      awaitable in a script, and the constraint is what keeps the cast from boxing
  public void AwaitOnCompleted<TA, TSM>(ref TA awaiter, ref TSM sm)
    where TA : IParkable where TSM : IAsyncStateMachine
  {
    awaiter.Park(_coro);
  }

  public void AwaitUnsafeOnCompleted<TA, TSM>(ref TA awaiter, ref TSM sm)
    where TA : IParkable where TSM : IAsyncStateMachine
  {
    awaiter.Park(_coro);
  }
}

//NOTE: every branch steps once per frame in order, and the first to finish ends it - the
//      rest are cancelled where they stand, which is BHL's paral
// Every branch steps once per frame in order, and the first to finish ends it - the rest are
// cancelled where they stand, which is BHL's paral.
//
//NOTE: pooled, and so is the array of branches - a 'params Node[]' would allocate one per
//      paral entered, which in a script full of parals is most of what a frame costs
public sealed class Paral : Node
{
  Node[] _kids = new Node[8];
  int _count;
  bool _all;
  bool _done;
  bool _pooled;

  [ThreadStatic] static Paral _free;
  Paral _next;

  static Paral Rent(bool all)
  {
    var p = _free;
    if(p == null)
      p = new Paral();
    else
    {
      _free = p._next;
      p._next = null;
    }
    p._all = all;
    p._count = 0;
    p._done = false;
    p._pooled = false;
    return p;
  }

  //NOTE: the array grows with the widest paral this slot has held and stays that size - a
  //      frame full of fibers pays for it once
  void Add(Node n)
  {
    if(_count == _kids.Length)
      Array.Resize(ref _kids, _kids.Length * 2);
    _kids[_count++] = n;
  }

  //NOTE: the branches are already running when they get here - calling a coro starts it, the
  //      way BHL's paral does. A branch needing statements of its own is Co.Do
  public static Paral Any(Node a, Node b) { return Make(false, a, b, null, null); }
  public static Paral Any(Node a, Node b, Node c) { return Make(false, a, b, c, null); }
  public static Paral Any(Node a, Node b, Node c, Node d) { return Make(false, a, b, c, d); }
  public static Paral All(Node a, Node b) { return Make(true, a, b, null, null); }
  public static Paral All(Node a, Node b, Node c) { return Make(true, a, b, c, null); }
  public static Paral All(Node a, Node b, Node c, Node d) { return Make(true, a, b, c, d); }

  //NOTE: for a branch count the overloads do not cover - this one allocates the array
  public static Paral Any(params Node[] kids) { return Make(false, kids); }
  public static Paral All(params Node[] kids) { return Make(true, kids); }

  static Paral Make(bool all, Node a, Node b, Node c, Node d)
  {
    var p = Rent(all);
    p.Add(a);
    p.Add(b);
    if(c != null) p.Add(c);
    if(d != null) p.Add(d);
    return p;
  }

  static Paral Make(bool all, Node[] kids)
  {
    var p = Rent(all);
    for(int i = 0; i < kids.Length; ++i)
      p.Add(kids[i]);
    return p;
  }

  public override bool Done { get { return _done; } }

  public override bool Tick()
  {
    bool any_running = false;
    for(int i = 0; i < _count; ++i)
    {
      if(_kids[i] == null)
        continue;
      if(_kids[i].Tick())
      {
        any_running = true;
        continue;
      }
      //NOTE: paral stops at the first branch that finishes; paral_all waits for the rest
      if(!_all)
      {
        Cancel();
        _done = true;
        return false;
      }
      _kids[i].Release();
      _kids[i] = null;
    }
    if(!any_running)
      _done = true;
    return any_running;
  }

  public override void Cancel()
  {
    for(int i = 0; i < _count; ++i)
    {
      if(_kids[i] == null)
        continue;
      _kids[i].Cancel();
      _kids[i].Release();
      _kids[i] = null;
    }
    _done = true;
  }

  public override void Release()
  {
    if(!_done || _pooled)
      return;
    _pooled = true;
    ++gen;
    for(int i = 0; i < _count; ++i)
      _kids[i] = null;
    _count = 0;
    _next = _free;
    _free = this;
  }
}

// What the host ticks. BHL's VM keeps a list of fibers and steps each one per frame; this is
// the same list by another name, and the only place a coro is launched from outside one.
public sealed class Coros
{
  struct Root
  {
    public Node node;
    //NOTE: what to call when it ends, which is how an ordinary async method waits on one
    public Action done;
  }

  readonly List<Root> _roots = new List<Root>();
  //NOTE: one started from inside a tick joins the next frame rather than this one, so the
  //      list cannot grow while it is being walked
  readonly List<Root> _pending = new List<Root>();
  bool _ticking;

  public int Count { get { return _roots.Count + _pending.Count; } }

  public Handle Start(Node n) { return Start(n, null); }

  public Handle Start(Node n, Action on_done)
  {
    if(n == null)
      throw new ArgumentNullException("n");
    var r = new Root() { node = n, done = on_done };
    (_ticking ? _pending : _roots).Add(r);
    return new Handle(n);
  }

  //NOTE: how a plain async method - a UniTask, a Task, anything the compiler lowers - waits
  //      on a coro. The coro is ticked here; finishing invokes the continuation that method
  //      left behind. Without this its awaiter would park and nobody would ever wake it
  public CoroAwaiter Await(Node n)
  {
    var a = new CoroAwaiter();
    Start(n, a.Finish);
    return a;
  }

  //NOTE: one frame for everything running
  public void Tick()
  {
    _ticking = true;
    try
    {
      int w = 0;
      for(int i = 0; i < _roots.Count; ++i)
      {
        var r = _roots[i];
        if(r.node.Tick())
        {
          _roots[w++] = r;
          continue;
        }
        //NOTE: nobody above a root hands it back, so this is where it happens
        r.node.Release();
        if(r.done != null)
          r.done();
      }
      _roots.RemoveRange(w, _roots.Count - w);
    }
    finally
    {
      _ticking = false;
    }

    for(int i = 0; i < _pending.Count; ++i)
      _roots.Add(_pending[i]);
    _pending.Clear();
  }

  //NOTE: the same unwinding a losing paral branch gets - defers run
  public bool Stop(Handle h)
  {
    var n = h.Node;
    if(n == null)
      return false;

    int at = IndexOf(_roots, n);
    var list = _roots;
    if(at < 0)
    {
      at = IndexOf(_pending, n);
      list = _pending;
    }
    if(at < 0)
      return false;

    var done = list[at].done;
    list.RemoveAt(at);
    n.Cancel();
    n.Release();
    //NOTE: whoever was waiting on it is let go - a stopped coro is still a finished one
    if(done != null)
      done();
    return true;
  }

  static int IndexOf(List<Root> l, Node n)
  {
    for(int i = 0; i < l.Count; ++i)
      if(l[i].node == n)
        return i;
    return -1;
  }

  public void StopAll()
  {
    Drop(_roots);
    Drop(_pending);
  }

  static void Drop(List<Root> l)
  {
    for(int i = 0; i < l.Count; ++i)
    {
      l[i].node.Cancel();
      l[i].node.Release();
      if(l[i].done != null)
        l[i].done();
    }
    l.Clear();
  }
}

// What an ordinary async method awaits. Unlike the awaiter a coro uses on another coro, this
// one really does store a continuation and really does invoke it - the coro is driven by the
// Coros it was handed to, and completing wakes whoever was waiting.
//
//NOTE: cancellation does not flow the other way - cancelling the awaiting UniTask leaves the
//      coro running, and it has to be stopped through its handle
public sealed class CoroAwaiter : INotifyCompletion
{
  Action _cont;
  bool _done;

  public CoroAwaiter GetAwaiter() { return this; }

  public bool IsCompleted { get { return _done; } }
  public void GetResult() {}

  public void OnCompleted(Action c)
  {
    if(_done)
      c();
    else
      _cont = c;
  }

  internal void Finish()
  {
    _done = true;
    var c = _cont;
    _cont = null;
    if(c != null)
      c();
  }
}

//NOTE: a name for something that is running, which survives the node going back to the pool -
//      holding the node itself would name whoever rents it next
public readonly struct Handle
{
  readonly Node _n;
  readonly int _gen;

  internal Handle(Node n) { _n = n; _gen = n.gen; }

  //NOTE: null once the node has been handed back, so Stop on a finished coro does nothing
  internal Node Node { get { return _n != null && _n.gen == _gen ? _n : null; } }

  public bool Running { get { return Node != null && !_n.Done; } }
}

//NOTE: one cleanup, for when that is all there is. The lambda captures, which is an
//      allocation every time the block is entered - see Defer.On for the one that doesn't
public readonly struct Defer : IDisposable
{
  readonly Action _act;
  public Defer(Action act) { _act = act; }
  public void Dispose() { _act(); }

  //NOTE: 'using(Defer.On(ui, static x => x.Hide()))' - the state travels beside the action
  //      instead of inside it, so the lambda captures nothing and the compiler caches it.
  //      A factory because a constructor cannot infer its type argument
  public static Defer<T> On<T>(T state, Action<T> act) { return new Defer<T>(state, act); }
}

public readonly struct Defer<T> : IDisposable
{
  readonly T _state;
  readonly Action<T> _act;
  public Defer(T state, Action<T> act) { _state = state; _act = act; }
  public void Dispose() { _act(_state); }
}

// A plain func defers too, and it has no coro to hang them on - so it makes a scope. One
// 'using' however many cleanups, where 'using var _' twice is CS0128.
//
//   using var d = Defers.New();
//   d.Add(() => a());
//   d.Add(() => b());
//
// Coro.Defer is the one to reach for inside a coro: no scope at all, and it survives being
// cancelled. Calling it from a plain helper would attach to whatever coro is running up the
// stack and fire when *that* ends, which is why these are named apart.
//
//NOTE: a ref struct, so it cannot be copied into a field, a lambda or another frame - two
//      copies would run the cleanups twice and hand the same list back to the pool twice
public ref struct Defers
{
  [ThreadStatic] static Stack<List<Action>> _pool;
  List<Action> _list;

  public static Defers New()
  {
    if(_pool == null)
      _pool = new Stack<List<Action>>();
    return new Defers() { _list = _pool.Count > 0 ? _pool.Pop() : new List<Action>() };
  }

  public void Add(Action a) { _list.Add(a); }

  public void Dispose()
  {
    for(int i = _list.Count; i-- > 0;)
      _list[i]();
    _list.Clear();
    _pool.Push(_list);
  }
}

}
