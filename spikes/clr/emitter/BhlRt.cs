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
  //NOTE: what the double can't carry rides here, still reachable through a base reference -
  //      a virtual coro method or a func pointer hands back a frame class the caller can't name
  public abstract class Coro<T> : Coro
  {
    public T __valt;
  }

  public static class CoroPool<T> where T : Coro
  {
    [ThreadStatic]
    public static T head;
  }

  //NOTE: a coroutine native is written against the VM's own protocol - it is ticked with an
  //      ExecState until the status stops saying RUNNING and leaves its result on the stack,
  //      which is a frame's MoveNext by another name
  public sealed class NativeCoro : Coro
  {
    Coroutine _co;
    public NativeCoro __next;

    public static NativeCoro Get(Coroutine co)
    {
      var c = CoroPool<NativeCoro>.head;
      if(c == null)
        c = new NativeCoro();
      else
      {
        CoroPool<NativeCoro>.head = c.__next;
        c.__next = null;
      }
      c._co = co;
      return c;
    }

    public override bool MoveNext()
    {
      //NOTE: a native that finished within its own call has no coroutine at all
      if(_co == null)
        return false;

      Natives.exec.status = BHS.SUCCESS;
      _co.Tick(Natives.exec);
      return Natives.exec.status == BHS.RUNNING;
    }

    public override void Dispose()
    {
      if(_co != null)
      {
        CoroutinePool.Del(Natives.exec, _co);
        _co = null;
      }
      __next = CoroPool<NativeCoro>.head;
      CoroPool<NativeCoro>.head = this;
    }
  }

  //NOTE: a native binding is written against the VM's stack - it pops its args off exec.stack
  //      and pushes its result back. Generated code has no stack, so it borrows a real one.
  //      That way every existing binding keeps working with no second surface to maintain.
  public static class Natives
  {
    public static VM.ExecState exec = new VM.ExecState();

    //NOTE: only needed by bindings that reach for it, e.g. to start a fiber
    public static VM vm
    {
      get { return exec.vm; }
      set { exec.vm = value; }
    }

    //NOTE: what typeof(X) is in BHL - the type symbol itself, resolved once at bind time
    //      because generated code has no symbols of its own
    public static IType ResolveType(Types ts, string path)
    {
      var s = ts.ns.ResolveSymbolByPath(new NamePath(path));
      if(s is IType t)
        return t;
      throw new Exception("type not found: '" + path + "'");
    }

    //NOTE: an 'any' is whatever the Val holds, so it travels as the Val itself rather than
    //      being unpacked into something the generated code would have to name
    public static void PushVal(Val v) { exec.stack.Push(v); }
    public static Val PopVal() { return exec.stack.Pop(); }

    public static void PushObj(object o, IType t) { exec.stack.Push(Val.NewObj(o, t)); }
    public static object PopObj() { return exec.stack.PopRelease().obj; }

    public static void PushType(IType t) { exec.stack.Push(Val.NewObj(t, Types.Type)); }

    public static FuncSymbolNative Resolve(Types ts, string path)
    {
      var s = ts.ns.ResolveSymbolByPath(new NamePath(path));
      if(s is FuncSymbolNative n)
        return n;
      throw new Exception("native not found: '" + path + "'");
    }

    public static void Call(FuncSymbolNative n, uint args_bits)
    {
      exec.status = BHS.SUCCESS;
      var co = n.cb(exec, new FuncArgsInfo(args_bits));
      if(co != null)
        throw new Exception("native '" + n.name + "' is a coroutine, not supported yet");
    }

    //NOTE: the same call, kept so the frame can tick it to the end
    public static Coro MakeCoro(FuncSymbolNative n, uint args_bits)
    {
      exec.status = BHS.SUCCESS;
      return NativeCoro.Get(n.cb(exec, new FuncArgsInfo(args_bits)));
    }

    public static void PushInt(double v) { exec.stack.Push(Val.NewInt(v)); }
    public static void PushFlt(double v) { exec.stack.Push(Val.NewFlt(v)); }
    public static void PushStr(string v) { exec.stack.Push(Val.NewStr(v)); }
    public static void PushBool(bool v) { exec.stack.Push(Val.NewBool(v)); }

    public static double PopNum() { return exec.stack.PopRelease().num; }
    public static string PopStr() { return exec.stack.PopRelease().str; }
    public static bool PopBool() { return exec.stack.PopRelease().bval; }
  }

  //NOTE: BHL's (string) cast, which C#'s Convert doesn't match for a bool - BHL says 1 and 0.
  //      Overloads rather than one object version, so the right one is picked at compile time
  //NOTE: widening into an 'any'
  //NOTE: BHL's TryGet hands back both the flag and the value, where C# takes an out param
  public static (bool, V) TryGet<K, V>(System.Collections.Generic.Dictionary<K, V> d, K k)
  {
    V v;
    bool ok = d.TryGetValue(k, out v);
    return (ok, v);
  }

  //NOTE: what an 'any' holds is a question only the Val can answer, and the VM answers it
  //      the same way for its own 'is'
  public static bool Is(Val v, IType t) { return Types.Is(v, t); }

  //NOTE: a []any over a typed array is a view of the very same list, which is what BHL has -
  //      and storing the wrong thing through it fails there too, by the VM's own check
  public class AnyList<T> : System.Collections.Generic.IList<Val>
  {
    public System.Collections.Generic.List<T> inner;

    public AnyList(System.Collections.Generic.List<T> inner) { this.inner = inner; }

    public static T Unwrap(Val v)
    {
      var t = typeof(T);
      if(t == typeof(long) && v.type == Types.Int) return (T)(object)(long)v.num;
      if(t == typeof(double) && (v.type == Types.Float || v.type == Types.Int))
        return (T)(object)v.num;
      if(t == typeof(string) && v.type == Types.String) return (T)(object)v.str;
      if(t == typeof(bool) && v.type == Types.Bool) return (T)(object)v.bval;
      if(v.obj is T o) return o;

      throw new Exception("Invalid array item: '" + (v.type == null ? "?" : v.type.GetName()) +
        "' can't be stored in '[]" + typeof(T).Name + "'");
    }

    static Val Wrap(T x)
    {
      if(x is long l) return Val.NewInt(l);
      if(x is double d) return Val.NewFlt(d);
      if(x is string s) return Val.NewStr(s);
      if(x is bool b) return Val.NewBool(b);
      return Val.NewObj(x, Types.Any);
    }

    public Val this[int i]
    {
      get { return Wrap(inner[i]); }
      set { inner[i] = Unwrap(value); }
    }

    public int Count { get { return inner.Count; } }
    public bool IsReadOnly { get { return false; } }
    public void Add(Val v) { inner.Add(Unwrap(v)); }
    public void Insert(int i, Val v) { inner.Insert(i, Unwrap(v)); }
    public void RemoveAt(int i) { inner.RemoveAt(i); }
    public void Clear() { inner.Clear(); }
    public int IndexOf(Val v) { return inner.IndexOf(Unwrap(v)); }
    public bool Contains(Val v) { return inner.Contains(Unwrap(v)); }
    public bool Remove(Val v) { return inner.Remove(Unwrap(v)); }

    public void CopyTo(Val[] to, int at)
    {
      for(int i = 0; i < inner.Count; ++i)
        to[at + i] = Wrap(inner[i]);
    }

    public System.Collections.Generic.IEnumerator<Val> GetEnumerator()
    {
      foreach(var x in inner)
        yield return Wrap(x);
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
    {
      return GetEnumerator();
    }
  }

  public static System.Collections.Generic.IList<Val> AsAnyList<T>(
    System.Collections.Generic.List<T> l)
  {
    return l == null ? null : new AnyList<T>(l);
  }

  //NOTE: an 'any' is kept as the Val itself, so widening one is a no-op
  public static Val ToVal(Val v) { return v; }
  public static Val ToVal(IType v) { return Val.NewObj(v, Types.Type); }
  //NOTE: anything else needs the BHL type to tag the Val with, the way the stack does
  public static Val ToVal(object o, IType t) { return Val.NewObj(o, t); }
  //NOTE: an int literal would be ambiguous between the long and the Val, which converts
  //      from one implicitly
  public static Val ToVal(int v) { return Val.NewInt(v); }
  public static Val ToVal(long v) { return Val.NewInt(v); }
  public static Val ToVal(double v) { return Val.NewFlt(v); }
  public static Val ToVal(bool v) { return Val.NewBool(v); }
  public static Val ToVal(string v) { return Val.NewStr(v); }

  //NOTE: an 'any' converts by what it holds, the way the VM reads the Val
  public static string ToStr(Val v)
  {
    if(v.type == Types.String) return v.str;
    if(v.type == Types.Bool) return ToStr(v.bval);
    return ToStr(v.num);
  }

  //NOTE: an int literal would be ambiguous between the long and the Val, which converts
  //      from one implicitly
  public static string ToStr(int v) { return ToStr((long)v); }
  public static string ToStr(bool v) { return v ? "1" : "0"; }
  public static string ToStr(long v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }
  public static string ToStr(double v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }
  public static string ToStr(string v) { return v; }
  public static string ToStr(object v) { return System.Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }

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
