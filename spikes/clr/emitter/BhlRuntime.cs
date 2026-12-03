using System;
using System.Collections.Generic;

namespace bhl.spike.clr
{

// What generated coroutine code runs against. The lowerings here are the ones the probes in
// tests/test_clr_spike.cs established against the VM.
public static class BhlRuntime
{
  public struct Tick {}

  //NOTE: how a top level coro hands its value back to whoever ticked it - between two frames
  //      the result is read straight off the callee, see Coro.__val
  public class Ret
  {
    public double val;

  }

  //NOTE: BHL's typeof() is a type symbol; a native taking System.Type wants the type the
  //      symbol stands for, which a native one carries and a script one does not
  public static Type AsType(IType t)
  {
    var nat = t as INativeType;
    return nat != null ? nat.GetNativeType() : null;
  }

  //NOTE: what a generated state machine derives from - it's an IEnumerator<Tick> so it drops
  //      into the same drive loops wherever one is stepped, and a CoroLite.Node so whatever
  //      drives a CoroLite coro drives one of these too. The two agree on what a step is:
  //      Tick and MoveNext both say 'still running', Release and Dispose both pool it
  public abstract class Coro : CoroLite.Node, IEnumerator<Tick>
  {
    public override bool Tick() { return MoveNext(); }

    //NOTE: a generated frame is stepped by a driver, never awaited - and an awaiter reading
    //      false simply parks and steps it, which is what it would do anyway
    public override bool Done { get { return false; } }

    public override void Release() { Dispose(); }
    public override void Cancel() { Dispose(); }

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

    //NOTE: a run leaves its unfinished state machines pooled, holding the sim and the VM it
    //      ran against - the next run must not be handed one of those
    static CoroPool()
    {
      Natives.OnReset += () => head = null;
    }
  }

  //NOTE: a plain method may implement a coro one - BHL allows it - and the caller still
  //      steps a Coro, so it gets one that is finished already and carrying the value
  public sealed class DoneVal : Coro
  {
    public DoneVal __next;

    public static Coro Make(double v)
    {
      var c = CoroPool<DoneVal>.head;
      if(c == null)
        c = new DoneVal();
      else
      {
        CoroPool<DoneVal>.head = c.__next;
        c.__next = null;
      }
      c.__val = v;
      return c;
    }

    public override bool MoveNext() { return false; }

    public override void Dispose()
    {
      __next = CoroPool<DoneVal>.head;
      CoroPool<DoneVal>.head = this;
    }
  }

  public sealed class DoneCoro<T> : Coro<T>
  {
    public DoneCoro<T> __next;

    public static Coro Make(T v)
    {
      var c = CoroPool<DoneCoro<T>>.head;
      if(c == null)
        c = new DoneCoro<T>();
      else
      {
        CoroPool<DoneCoro<T>>.head = c.__next;
        c.__next = null;
      }
      c.__valt = v;
      return c;
    }

    public override bool MoveNext() { return false; }

    public override void Dispose()
    {
      __next = CoroPool<DoneCoro<T>>.head;
      CoroPool<DoneCoro<T>>.head = this;
    }
  }

  public static Coro Done() { return DoneVal.Make(0); }
  public static Coro Done(double v) { return DoneVal.Make(v); }
  public static Coro DoneT<T>(T v) { return DoneCoro<T>.Make(v); }

  //NOTE: a coroutine native is written against the VM's own protocol - it is ticked with an
  //      ExecState until the status stops saying RUNNING and leaves its result on the stack,
  //      which is a frame's MoveNext by another name
  public sealed class NativeCoro : Coro
  {
    Coroutine _co;
    //NOTE: the generated state machines guard this the same way - pooling twice hands the
    //      same instance to two owners, and the first to finish cleans up under the other
    bool _pooled;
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
      c._pooled = false;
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
      if(_pooled)
        return;
      _pooled = true;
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
    //NOTE: one per thread - the bot runs its seeds in parallel over a shared VM, and a stack
    //      two of them push onto hands each other's arguments to the natives they call
    [ThreadStatic]
    static VM.ExecState _exec;

    public static VM.ExecState exec
    {
      get
      {
        if(_exec == null)
          _exec = new VM.ExecState();
        return _exec;
      }
      set { _exec = value; }
    }

    //NOTE: only needed by bindings that reach for it, e.g. to start a fiber
    public static VM vm
    {
      get { return exec.vm; }
      set { exec.vm = value; }
    }

    //NOTE: a native may belong to an imported module rather than to the host's Types - the
    //      std library is a module - so the module the code was compiled against is asked
    //      first, and it is the one that links the imports
    static Symbol Find(Types ts, Namespace ns, string path)
    {
      var p = new NamePath(path);
      return (ns != null ? ns.ResolveSymbolByPath(p) : null) ?? ts.ns.ResolveSymbolByPath(p);
    }

    //NOTE: what typeof(X) is in BHL - the type symbol itself, resolved once at bind time
    //      because generated code has no symbols of its own
    public static IType ResolveType(Types ts, string path, Namespace ns = null)
    {
      if(Find(ts, ns, path) is IType t)
        return t;
      throw new Exception("type not found: '" + path + "'");
    }

    //NOTE: an 'any' is whatever the Val holds, so it travels as the Val itself rather than
    //      being unpacked into something the generated code would have to name
    public static void PushVal(Val v) { exec.stack.Push(v); }
    public static Val PopVal() { return exec.stack.Pop(); }

    public static void PushObj(object o, IType t)
    {
      //NOTE: an array pushed as a plain object skips the conversion a crossing needs
      if(o != null && t is ArrayTypeSymbol)
        throw new Exception("array '" + t + "' pushed as a plain object (" +
          o.GetType().Name + ")");
      exec.stack.Push(Val.NewObj(o, t));
    }

    //NOTE: a BHL array lives in a Val as whatever its type symbol keeps there - the VM's own
    //      ValList of Vals, or the native list a binding hands over. Only the symbol knows
    //      which, so the crossing goes through its element accessors
    public static void PushList<T>(System.Collections.Generic.List<T> l, IType t)
    {
      PushListTo(exec, l, t);
    }

    //NOTE: the same crossing onto a stack that isn't this side's own - the VM calling in
    //      brings its own ExecState rather than borrowing ours
    public static void PushListTo<T>(VM.ExecState exec, System.Collections.Generic.List<T> l, IType t)
    {
      var arr = (ArrayTypeSymbol)t;
      var v = new Val();
      arr.ArrCreate(exec.vm, ref v);
      //NOTE: the list this side holds is already the one a binding over a C# method wants
      if(v.obj is System.Collections.Generic.IList<T> && l != null)
      {
        //NOTE: the VM reads an array through the type's own accessors, which know one
        //      representation - handing it another kind of list corrupts whoever reads it
        //      next rather than failing here, so it fails here instead
        if(l.GetType() != v.obj.GetType())
          throw new Exception("array '" + t + "' is a " + v.obj.GetType().Name +
            ", this side holds a " + l.GetType().Name);
        v.SetObj(l, t);
        exec.stack.Push(v);
        return;
      }
      if(l != null)
      {
        var item = ((ArrayTypeSymbol)t).item_type.Get();
        foreach(var it in l)
        {
          var iv = ItemVal(it, item);
          arr.ArrAdd(v, iv);
          iv._refc?.Release();
        }
      }
      exec.stack.Push(v);
    }

    public static System.Collections.Generic.List<T> PopList<T>(IType t)
    {
      return PopListFrom<T>(exec, t);
    }

    public static System.Collections.Generic.List<T> PopListFrom<T>(VM.ExecState exec, IType t)
    {
      var v = exec.stack.Pop();
      //NOTE: the binding kept a list of the very type this side has - no crossing to do, and
      //      keeping it is what makes a native handing an array back alias, as the VM does
      //shortcut: a pooled one is copied instead - the Val going away returns it to the pool
      //          and whoever gets it next is using the same object, so the alias cannot be
      //          kept. Upgrade when a script needs to write through a native's array
      if(v.obj is System.Collections.Generic.List<T> same)
      {
        var res_same = v._refc == null
          ? same : new System.Collections.Generic.List<T>(same);
        v._refc?.Release();
        return res_same;
      }
      //NOTE: read through the type the value carries, not the one this side expected - a
      //      binding's list is its own symbol over a RefcList and BHL's []int is a generic
      //      one over a ValList, and only the value knows which it is
      var arr = (v.type as ArrayTypeSymbol) ?? (ArrayTypeSymbol)t;
      int n = v.obj == null ? 0 : arr.ArrCount(v);
      var res = new System.Collections.Generic.List<T>(n);
      for(int i = 0; i < n; ++i)
      {
        var iv = arr.ArrGetAt(v, i);
        res.Add(As<T>(iv));
        iv._refc?.Release();
      }
      v._refc?.Release();
      return res;
    }

    //shortcut: one level deep, an array of arrays crossing to a VM written native would need
    //          the inner ValList built too - upgrade when a binding asks for one
    static Val ItemVal<T>(T v, IType t)
    {
      if(v is Val val) return val.Clone();
      if(t == Types.String) return Val.NewStr((string)(object)v);
      if(t == Types.Bool) return Val.NewBool((bool)(object)v);
      if(t == Types.Float) return Val.NewFlt(System.Convert.ToDouble(v));
      if(t == Types.Int || t is EnumSymbol) return Val.NewInt(System.Convert.ToInt64(v));
      return Val.NewObj(v, t);
    }

    //NOTE: a native struct travels in a holder rather than boxed in the Val, and bindings go
    //      through the holder's own accessors rather than casting Val.obj - so this does too
    public static void PushStruct<T>(T v, IType t) where T : struct
    {
      exec.stack.Push(ValHolder<T>.NewVal(t, v));
    }

    public static T PopStruct<T>() where T : struct
    {
      var v = exec.stack.Pop();
      //NOTE: a holder is how a struct usually travels, but a binding may box it into the Val
      //      instead - which it is depends on the binding, not on the type
      T r = v.obj is T boxed ? boxed : ValHolder<T>.Ref(v);
      v._refc?.Release();
      return r;
    }
    public static object PopObj() { return exec.stack.PopRelease().obj; }

    public static void PushType(IType t) { exec.stack.Push(Val.NewObj(t, Types.Type)); }

    public static FuncSymbolNative Resolve(Types ts, string path, Namespace ns = null)
    {
      if(Find(ts, ns, path) is FuncSymbolNative n)
        return n;
      throw new Exception("native not found: '" + path + "'");
    }

    //NOTE: a native pops its own arguments, so a stack too short here was already wrong
    //      before this call - the name is the one piece the failure inside the shim loses
    static void Expect(FuncSymbolNative n, uint args_bits)
    {
      int want = new FuncArgsInfo(args_bits).CountArgs();
      if(exec.stack.sp < want)
        throw new Exception("native '" + n.name + "' wants " + want +
          " argument(s), the stack holds " + exec.stack.sp +
          " - something over-popped before it");
    }

    public static void Call(FuncSymbolNative n, uint args_bits)
    {
      Expect(n, args_bits);
      exec.status = BHS.SUCCESS;
      var co = n.cb(exec, new FuncArgsInfo(args_bits));
      if(co != null)
        throw new Exception("native '" + n.name + "' is a coroutine, not supported yet");
    }

    //NOTE: the same call, kept so the frame can tick it to the end
    public static Coro MakeCoro(FuncSymbolNative n, uint args_bits)
    {
      Expect(n, args_bits);
      exec.status = BHS.SUCCESS;
      return NativeCoro.Get(n.cb(exec, new FuncArgsInfo(args_bits)));
    }

    //NOTE: one static stack serves every generated script, so a script that throws between
    //      pushing its arguments and the call leaves them there and every later one reads
    //      another script's values - cleared where a run starts, so a failure stays its own
    //NOTE: every CoroPool<T> hooks this on first use, which is the only way to reach them
    //      all - each closed generic type has a pool of its own
    public static event Action OnReset;

    public static void Reset(VM vm)
    {
      exec.vm = vm;
      OnReset?.Invoke();
      while(exec.stack.sp > 0)
      {
        var v = exec.stack.Pop();
        v._refc?.Release();
      }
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

  //NOTE: an 'any' holds nothing when its Val was never given one
  public static bool IsNull(Val v)
  {
    return v.type == null || (v.obj == null && v.type != Types.String &&
      v.type != Types.Int && v.type != Types.Float && v.type != Types.Bool);
  }

  //NOTE: 'as' out of an 'any' - the value when it fits, null when it doesn't, which C# can't
  //      ask of a Val
  public static T As<T>(Val v)
  {
    //NOTE: BHL's 'as' reaches for numbers and bools too, where C#'s wants a reference type
    if(v.type == Types.String && v.str is T s) return s;
    if(v.type == Types.Bool && v.bval is T b) return b;
    if(v.type == Types.Int && (long)v.num is T i) return i;
    if(v.type == Types.Float && v.num is T f) return f;
    if(v.obj is T o) return o;
    return default(T);
  }

  //NOTE: what an 'any' holds is a question only the Val can answer, and the VM answers it
  //      the same way for its own 'is'
  public static bool Is(Val v, IType t)
  {
    if(Types.Is(v, t))
      return true;

    //NOTE: an 'any' holding a script class instance is tagged with no type of its own, so
    //      the object's C# type answers instead - which carries the BHL name
    return v.type == Types.Any && v.obj != null && IsNamed(v.obj.GetType(), t.GetName());
  }

  static bool IsNamed(System.Type cs, string bhl_name)
  {
    for(var b = cs; b != null; b = b.BaseType)
    {
      if(b.Name == bhl_name)
        return true;
      foreach(var i in b.GetInterfaces())
        if(i.Name == bhl_name)
          return true;
    }
    return false;
  }

  //NOTE: an 'any' is kept as the Val itself, so widening one is a no-op
  public static Val ToVal(Val v) { return v; }
  public static Val ToVal(IType v) { return Val.NewObj(v, Types.Type); }
  //NOTE: anything else needs the BHL type to tag the Val with, the way the stack does
  public static Val ToVal(object o, IType t) { return Val.NewObj(o, t); }

  //NOTE: a script class has no BHL type on this side - generated code is C# classes and
  //      nothing holds their symbols - so the Val carries the object and 'is' asks the
  //      object itself, see Is below
  public static Val ToVal(object o) { return Val.NewObj(o, Types.Any); }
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
