using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl
{

//NOTE: reads need val2native only; writes (Add, Insert, the indexer's set) need native2val as well,
//      which the adapter gets when it's made of a native list type
public class ValList<T> : IList<T>, IRefcounted, IDisposable
{
  Func<Val, T> val2native;

  //NOTE: null if the adapter can't write
  Func<ProxyType, T, Val> native2val;
  ProxyType item_type;

  ValList val_list;

  IType source_type;

  //NOTE: the BHL array it adapts and its type (null if not known), to pass the array back to BHL as is
  public ValList Source => val_list;
  public IType SourceType => source_type;

  public int Count => val_list.Count;

  public bool IsReadOnly => false;

  //NOTE: -1 means it's in released state,
  //      public only for quick inspection
  internal int _refs;

  public int refs => _refs;

  [ThreadStatic] static Pool<ValList<T>> _pool;

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  static Pool<ValList<T>> GetPool()
  {
    if(_pool == null)
      _pool = new Pool<ValList<T>>(32);
    return _pool;
  }

  static public ValList<T> New(ValList val_list, Func<Val, T> val2native, IType source_type = null)
  {
    var pool = GetPool();

    ValList<T> vls = null;
    if(pool.stack.Count == 0)
    {
      ++pool.miss;
      vls = new ValList<T>(val_list, val2native);
    }
    else
    {
      ++pool.hits;
      vls = pool.stack.Pop();
    }

    vls._refs = 1;
    vls.val_list = val_list;
    vls.val2native = val2native;
    vls.native2val = null;
    vls.item_type = default;
    vls.source_type = source_type;

    return vls;
  }

  //NOTE: the one which can write as well: the conversions and the item type are the native list type's
  static public ValList<T> New(ValList val_list, NativeListTypeSymbol<T> proxy, IType source_type = null)
  {
    var vls = New(val_list, proxy.Val2Native, source_type);
    vls.native2val = proxy.Native2Val;
    vls.item_type = proxy.item_type;
    return vls;
  }

  //NOTE: the result is owned by the caller: a value which is the refcounted item itself gets a reference
  //      of its own (the native side keeps the one it has), a holder made for the item already has one
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  Val ToVal(T item)
  {
    if(native2val == null)
      throw new InvalidOperationException("The list is read only: it's made without a native list type");
    var v = native2val(item_type, item);
    if(!typeof(T).IsValueType && v._refc != null && ReferenceEquals(v._refc, item))
      v._refc.Retain();
    return v;
  }

  public ValList(ValList val_list, Func<Val, T> val2native)
  {
    this.val_list = val_list;
    this.val2native = val2native;
  }

  public void Dispose()
  {
    Release();
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public T At(int idx)
  {
    var res = val2native(val_list[idx]);
    return res;
  }

  public void Retain()
  {
    if(_refs == -1)
      throw new Exception("Invalid state(-1)");
    ++_refs;
    val_list.Retain();
  }

  public void Release()
  {
    if(_refs == -1)
      throw new Exception("Invalid state(-1)");
    if(_refs == 0)
      throw new Exception("Double free(0)");

    --_refs;
    val_list.Release();
    if(_refs == 0)
      Del(this);
  }

  static void Del(ValList<T> lst)
  {
    if(lst._refs != 0)
      throw new Exception("Freeing invalid object, refs " + lst._refs);

    lst._refs = -1;

    //NOTE: back to this thread's pool rather than the one it was rented from - an object
    //      released on another thread would otherwise have two threads pushing into one stack
    GetPool().stack.Push(lst);
  }

  public struct Enumerator<T1> : IEnumerator<T1>
  {
    public T1 Current => target.At(idx);
    private int idx;
    private ValList<T1> target;

    public Enumerator(ValList<T1> target)
    {
      this.target = target;
      idx = -1;
    }

    public bool MoveNext() => ++idx < target.Count;

    public void Reset()
    {
      idx = -1;
    }

    object IEnumerator.Current => Current;

    public void Dispose()
    {
    }
  }

  public IEnumerator<T> GetEnumerator()
  {
    return new Enumerator<T>(this);
  }

  IEnumerator IEnumerable.GetEnumerator()
  {
    return GetEnumerator();
  }

  public void Add(T item)
  {
    //NOTE: the array takes the value over
    val_list.Add(ToVal(item));
  }

  public void Clear()
  {
    val_list.Clear();
  }

  public bool Contains(T item)
  {
    return IndexOf(item) != -1;
  }

  //NOTE: as ICollection<T> defines it, the index is the one in the target array
  public void CopyTo(T[] array, int array_idx)
  {
    if(array_idx < 0 || array.Length - array_idx < Count)
      throw new ArgumentException(string.Format("Array size {0} from index {1} is less than size {2}", array.Length, array_idx, Count));

    for(int i = 0; i < Count; i++)
      array[array_idx + i] = this[i];
  }

  public bool Remove(T item)
  {
    int idx = IndexOf(item);
    if(idx < 0)
      return false;
    RemoveAt(idx);
    return true;
  }

  public int IndexOf(T item)
  {
    //NOTE: no boxing of a struct and a null item is fine, unlike this[i].Equals(item)
    var cmp = EqualityComparer<T>.Default;
    for(int i = 0; i < Count; ++i)
    {
      if(cmp.Equals(this[i], item))
        return i;
    }

    return -1;
  }

  public void Insert(int idx, T item)
  {
    //NOTE: the array takes the value over
    val_list.Insert(idx, ToVal(item));
  }

  public void RemoveAt(int idx)
  {
    val_list.RemoveAt(idx);
  }

  public T this[int idx]
  {
    get => At(idx);
    set
    {
      var v = ToVal(value);
      //NOTE: ReplaceAt retains the new value and releases the one it replaces
      val_list.ReplaceAt(idx, v);
      v._refc?.Release();
    }
  }
}

}
