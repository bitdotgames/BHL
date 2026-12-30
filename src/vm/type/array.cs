using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl
{

public abstract class ArrayTypeSymbol : ClassSymbol
{
  public ProxyType item_type;

  //marshall factory version
  public ArrayTypeSymbol()
    : base(null, null)
  {
  }

  public ArrayTypeSymbol(Origin origin, string name, ProxyType item_type)
    : base(origin, name)
  {
    this.item_type = item_type;
  }

  protected virtual void DefineMembers()
  {
    //NOTE: must be first member of the class
    {
      var fn = new FuncSymbolNative(new Origin(), "Add", Types.Void, BindAdd,
        new FuncArgSymbol("o", item_type)
      );
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "RemoveAt", Types.Void, BindRemoveAt,
        new FuncArgSymbol("idx", Types.Int)
      );
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "Clear", Types.Void, BindClear);
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "Insert", Types.Void, BindInsert,
        new FuncArgSymbol("idx", Types.Int),
        new FuncArgSymbol("o", item_type)
      );
      this.Define(fn);
    }

    {
      var vs = new FieldSymbol(new Origin(), "Count", Types.Int, BindCount, null);
      this.Define(vs);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "IndexOf", Types.Int, BindIndexOf,
        new FuncArgSymbol("o", item_type)
      );
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "At", item_type, BindAt,
        new FuncArgSymbol("idx", Types.Int)
      );
      this.Define(fn);
    }
  }

  public override void Setup()
  {
    if(item_type.IsEmpty())
      throw new Exception("Invalid item type");

    this.creator = BindCreateArr;

    DefineMembers();

    base.Setup();
  }

  public ArrayTypeSymbol(Origin origin, string name)
    : base(origin, name)
  {
  }

  public ArrayTypeSymbol(Origin origin, ProxyType item_type)
    : this(origin, "[]" + item_type, item_type)
  {
  }

  void BindCreateArr(VM.ExecState exec, ref Val v, IType type)
  {
    ArrCreate(exec.vm, ref v);
  }

  void BindCount(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
  {
    v.SetNum(ArrCount(ctx));
  }

  Coroutine BindAdd(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var val);
    stack.Pop(out var arr);

    ArrAdd(arr, val);

    val._refc?.Release();
    arr._refc?.Release();
    return null;
  }

  Coroutine BindRemoveAt(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var idx);
    stack.Pop(out var arr);

    ArrRemoveAt(arr, idx);

    arr._refc?.Release();
    return null;
  }

  Coroutine BindIndexOf(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var val);
    stack.Pop(out var arr);

    int idx = ArrIndexOf(arr, val);

    val._refc?.Release();
    arr._refc?.Release();
    stack.Push(idx);
    return null;
  }

  Coroutine BindAt(VM.ExecState exec, FuncArgsInfo args_info)
  {
    int idx = exec.stack.PopFast();
    ref var arr = ref exec.stack.Peek();

    var res = ArrGetAt(arr, idx);

    arr._refc?.Release();
    arr = res;
    return null;
  }

  Coroutine BindClear(VM.ExecState exec, FuncArgsInfo args_info)
  {
    exec.stack.Pop(out var arr);

    ArrClear(arr);

    arr._refc?.Release();
    return null;
  }

  Coroutine BindInsert(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var val);
    stack.Pop(out var idx);
    stack.Pop(out var arr);

    ArrInsert(arr, idx, val);

    arr._refc?.Release();
    val._refc?.Release();
    return null;
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
    refs.Index(item_type);
  }

  //NOTE: an array can be written through a variable of a wider type ([]any), the item is checked here
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  protected void CheckItem(Val val)
  {
    var it = item_type.Get();
    if(val.type != it && !Types.IsStorableAs(val, it))
      throw new Exception("Invalid array item: '" + val.type?.GetName() + "' can't be stored in '" + GetName() + "'");
  }

  //NOTE: builds the list object the VM owns, so it takes the VM and nothing more
  public abstract void ArrCreate(VM vm, ref Val arr);
  public abstract int ArrCount(Val arr);
  public abstract void ArrAdd(Val arr, Val val);
  public abstract Val ArrGetAt(Val arr, int idx);
  public abstract void ArrSetAt(Val arr, int idx, Val val);
  public abstract void ArrRemoveAt(Val arr, int idx);
  public abstract int ArrIndexOf(Val arr, Val val);
  public abstract void ArrClear(Val arr);
  public abstract void ArrInsert(Val arr, int idx, Val val);

  //NOTE: items are numbers, so sorting raw doubles is enough and it doesn't move Vals around
  public void ArrSortNums(Val arr)
  {
    int count = ArrCount(arr);
    var nums = ArrayPool<double>.Shared.Rent(count);

    for(int i = 0; i < count; ++i)
      nums[i] = ArrGetAt(arr, i).num;

    Array.Sort(nums, 0, count);

    var item = item_type.Get();
    for(int i = 0; i < count; ++i)
    {
      Val val = nums[i];
      val.type = item;
      ArrSetAt(arr, i, val);
    }

    ArrayPool<double>.Shared.Return(nums);
  }

  //NOTE: items with equal keys keep their order. All keys are taken before anything is moved, so if 'key'
  //      throws the array stays as it was
  public void ArrSortBy(VM.ExecState exec, Val arr, VM.FuncPtr key)
  {
    int count = ArrCount(arr);
    var keys = ArrayPool<double>.Shared.Rent(count);
    var order = ArrayPool<int>.Shared.Rent(count);
    var items = ArrayPool<Val>.Shared.Rent(count);
    try
    {
      for(int i = 0; i < count; ++i)
      {
        exec.stack.Push(ArrGetAt(arr, i));
        exec.Call(key, 1);
        keys[i] = exec.stack.Pop().num;
        order[i] = i;

        if(ArrCount(arr) != count)
          throw new Exception("Array was changed while being sorted");
      }

      Array.Sort(keys, order, 0, count);

      for(int from = 0, i = 1; i <= count; ++i)
      {
        if(i < count && keys[i].Equals(keys[from]))
          continue;
        if(i - from > 1)
          Array.Sort(order, from, i - from);
        from = i;
      }

      for(int i = 0; i < count; ++i)
        items[i] = ArrGetAt(arr, i);
      for(int i = 0; i < count; ++i)
        ArrSetAt(arr, i, items[order[i]]);
      for(int i = 0; i < count; ++i)
        items[i]._refc?.Release();
    }
    finally
    {
      ArrayPool<double>.Shared.Return(keys);
      ArrayPool<int>.Shared.Return(order);
      ArrayPool<Val>.Shared.Return(items, clearArray: true);
    }
  }
}

//NOTE: operates on IList<Val> (e.g ValList)
public class GenericArrayTypeSymbol :
  ArrayTypeSymbol, IEquatable<GenericArrayTypeSymbol>, IEphemeralType
{
  public const uint CLASS_ID = 10;

  public GenericArrayTypeSymbol(Origin origin, ProxyType item_type)
    : base(origin, item_type)
  {
  }

  //marshall factory version
  public GenericArrayTypeSymbol()
    : base()
  {
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  static ValList AsValList(Val arr)
  {
    var lst = arr.obj as ValList;
    if(arr.obj != null && lst == null)
      //NOTE: the symbol it sits under too - a native list is a list of its own under a name
      //      of its own, and the pair is what says which side got it wrong
      throw new Exception("Not a ValList: " + arr.obj.GetType() + " under " + arr.type);
    return lst;
  }

  public override void ArrCreate(VM vm, ref Val arr)
  {
    arr.SetObj(ValList.New(vm), this);
  }

  public override int ArrCount(Val arr)
  {
    return AsValList(arr).Count;
  }

  public override void ArrAdd(Val arr, Val val)
  {
    CheckItem(val);
    var lst = AsValList(arr);
    lst.Add(val.Clone());
  }

  public override int ArrIndexOf(Val arr, Val val)
  {
    var lst = AsValList(arr);

    int idx = -1;
    for(int i = 0; i < lst.Count; ++i)
    {
      if(lst[i].IsDataEqual(ref val))
      {
        idx = i;
        break;
      }
    }

    return idx;
  }

  public override Val ArrGetAt(Val arr, int idx)
  {
    var lst = AsValList(arr);
    var res = lst[idx];
    res.RetainData();
    return res;
  }

  public override void ArrSetAt(Val arr, int idx, Val val)
  {
    CheckItem(val);
    var lst = AsValList(arr);
    //NOTE: ReplaceAt manages ownership
    lst.ReplaceAt(idx, val);
  }

  public override void ArrRemoveAt(Val arr, int idx)
  {
    var lst = AsValList(arr);
    lst.RemoveAt(idx);
  }

  public override void ArrClear(Val arr)
  {
    var lst = AsValList(arr);
    lst.Clear();
  }

  public override void ArrInsert(Val arr, int idx, Val val)
  {
    CheckItem(val);
    var lst = AsValList(arr);
    lst.Insert(idx, val.Clone());
  }

  public override uint ClassId()
  {
    return CLASS_ID;
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.SyncTypeRef(ctx, ref item_type);

    if(ctx.is_read)
    {
      name = "[]" + item_type;

      //NOTE: once we have all members unmarshalled we should actually Setup() the instance
      Setup();
    }
  }

  public override bool Equals(object o)
  {
    if(!(o is GenericArrayTypeSymbol))
      return false;
    return this.Equals((GenericArrayTypeSymbol)o);
  }

  public bool Equals(GenericArrayTypeSymbol o)
  {
    if(ReferenceEquals(o, null))
      return false;
    if(ReferenceEquals(this, o))
      return true;
    return item_type.Equals(o.item_type);
  }

  public override int GetHashCode()
  {
    return name.GetHashCode();
  }
}

//NOTE: operates on IList (not compatible with ValList)
public abstract class NativeListTypeSymbol :
  ArrayTypeSymbol, IEquatable<NativeListTypeSymbol>
{
  public const uint CLASS_ID = 24;

  public NativeListTypeSymbol(
    Origin origin, string name, ProxyType item_type)
    : base(origin, name, item_type)
  {
  }

  //NOTE: defines the native list type unless it's already defined (e.g. by other bindings
  //      with the same item type) and returns it, a defined one must be of the same T
  public static NativeListTypeSymbol<T> DefineOnce<T>(
    Namespace ns, string name,
    Func<Val, T> val2native,
    Func<ProxyType, T, Val> native2val,
    ProxyType item_type
  )
  {
    var defined = ns.Resolve(name);
    if(defined != null)
    {
      if(defined is NativeListTypeSymbol<T> typed)
        return typed;
      throw new Exception($"'{name}' is already defined and it's not a native list of {typeof(T).Name}");
    }

    var lst = new NativeListTypeSymbol<T>(new Origin(), name, val2native, native2val, item_type);
    lst.Setup();
    ns.Define(lst);
    return lst;
  }

  //NOTE: the one for C# bindings sources read by the compiler (BHL_FRONT): no native type and conversions
  public static void DefineOnce(Namespace ns, string name, ProxyType item_type)
  {
    DefineOnce<object>(ns, name, null, null, item_type);
  }

  //NOTE: making it sort of 'inherit' from the base GenericArrayTypeSymbol
  protected override HashSet<IInstantiable> CollectAllRelatedTypesSet()
  {
    var related_types = new HashSet<IInstantiable>();
    related_types.Add(this);
    var arr_type = new GenericArrayTypeSymbol(new Origin(), item_type);
    arr_type.Setup();
    related_types.Add(arr_type);
    return related_types;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public static IList AsIList(Val arr)
  {
    var lst = arr.obj as IList;
    if(arr.obj != null && lst == null)
      throw new Exception("Not an IList: " + arr.obj.GetType().Name);
    return lst;
  }

  public abstract IList CreateList(VM vm);

  public override void ArrCreate(VM vm, ref Val arr)
  {
    arr.SetObj(CreateList(vm), this);
  }

  public override int ArrCount(Val arr)
  {
    return AsIList(arr).Count;
  }

  public override void ArrRemoveAt(Val arr, int idx)
  {
    AsIList(arr).RemoveAt(idx);
  }

  public override void ArrClear(Val arr)
  {
    AsIList(arr).Clear();
  }

  public override uint ClassId()
  {
    throw new NotImplementedException();
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
  }

  public override void Sync(marshall.SyncContext ctx)
  {
  }

  public override bool Equals(object o)
  {
    if(!(o is NativeListTypeSymbol))
      return false;
    return this.Equals((NativeListTypeSymbol)o);
  }

  //NOTE: unlike GenericArrayTypeSymbol, whose name is derived from its item type, a native
  //      list's name is supplied by whoever defines it and says nothing about the item type,
  //      so comparing item types alone would both break the GetHashCode() contract below
  //      (equal instances hashing apart, i.e. a HashSet missing them) and conflate two lists
  //      that merely agree on the item type while being backed by different native
  //      containers and conversions
  public bool Equals(NativeListTypeSymbol o)
  {
    if(ReferenceEquals(o, null))
      return false;
    if(ReferenceEquals(this, o))
      return true;
    return name == o.name && item_type.Equals(o.item_type);
  }

  public override int GetHashCode()
  {
    return name.GetHashCode();
  }
}

//TODO: should it implement INativeType?
//NOTE: operates on IList<T>
public class NativeListTypeSymbol<T> : NativeListTypeSymbol
{
  Func<Val, T> val2native;
  public Func<Val, T> Val2Native => val2native;

  //NOTE: gives a value the caller owns: one which tracks a refcounted item retains it
  Func<ProxyType, T, Val> native2val;
  public Func<ProxyType, T, Val> Native2Val => native2val;

  public NativeListTypeSymbol(
    Origin origin, string name,
    Func<Val, T> val2native,
    Func<ProxyType, T, Val> native2val,
    ProxyType item_type
  )
    : base(origin, name, item_type)
  {
    this.val2native = val2native;
    this.native2val = native2val;
  }

  public override IList CreateList(VM vm)
  {
    return new List<T>();
  }

  //NOTE: a native list of this type, or the BHL array itself when the list is an adapter of one
  //      (a native function returning its array argument): BHL gets its own array back
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void SetList(ref Val v, IList<T> list)
  {
    if(list is ValList<T> adapter && adapter.SourceType != null)
    {
      adapter.Source.Retain();
      v.SetObj(adapter.Source, adapter.SourceType);
    }
    else
      v.SetObj(list, this);
  }

  //NOTE: copies a BHL array (a native list or a BHL one) into a native list kept by the caller,
  //      e.g. a field, which can be a class (List<T>) or a struct (HList<T>). It gets a new list:
  //      the one it had is left as it was for whoever else holds it (a script which read the field
  //      before assigning it) - a copy of a struct list may share its storage as well.
  //      null makes it default (null or an empty struct)
  public void CopyTo<TList>(Val src, ref TList dst) where TList : IList<T>, new()
  {
    if(src.obj == null)
    {
      dst = default;
      return;
    }
    //NOTE: a list assigned to itself, always false for a struct
    if(!typeof(TList).IsValueType && ReferenceEquals(src.obj, dst))
      return;
    dst = new TList();
    CopyItems(src, ref dst);
  }

  //NOTE: the one for a list kept as IList<T>: it gets a new List<T>, unless it holds a list of
  //      another class, which is updated in place - how to make another one of it isn't known here
  public void CopyTo(Val src, ref IList<T> dst)
  {
    if(src.obj == null)
    {
      dst = null;
      return;
    }
    if(ReferenceEquals(src.obj, dst))
      return;
    if(dst == null || dst.GetType() == typeof(List<T>))
      dst = new List<T>();
    CopyItems(src, ref dst);
  }

  void CopyItems<TList>(Val src, ref TList dst) where TList : IList<T>
  {
    var src_type = (ArrayTypeSymbol)src.type;
    //NOTE: a native list of the same items gives them as they are, no conversion to a Val and back
    var native_src = src.obj as IList<T>;
    int count = native_src != null ? native_src.Count : src_type.ArrCount(src);
    int before = dst.Count;
    for(int i = 0; i < count; ++i)
    {
      T native;
      if(native_src != null)
        native = native_src[i];
      else
      {
        var item = src_type.ArrGetAt(src, i);
        native = val2native(item);
        item.ReleaseData();
      }
      if(i < before)
        dst[i] = native;
      else
        dst.Add(native);
    }
    while(dst.Count > count)
      dst.RemoveAt(dst.Count - 1);
  }

  public override void ArrAdd(Val arr, Val val)
  {
    CheckItem(val);
    var lst = (IList<T>)arr.obj;
    lst.Add(val2native(val));
  }

  public override void ArrInsert(Val arr, int idx, Val val)
  {
    CheckItem(val);
    var lst = (IList<T>)arr.obj;
    lst.Insert(idx, val2native(val));
  }

  public override Val ArrGetAt(Val arr, int idx)
  {
    var lst = (IList<T>)arr.obj;
    //NOTE: native2val gives a value the caller owns
    return native2val(item_type, lst[idx]);
  }

  public override void ArrSetAt(Val arr, int idx, Val val)
  {
    CheckItem(val);
    var lst = (IList<T>)arr.obj;
    lst[idx] = val2native(val);
  }

  public override int ArrIndexOf(Val arr, Val val)
  {
    var lst = (IList<T>)arr.obj;
    return lst.IndexOf(val2native(val));
  }

  public override uint ClassId()
  {
    throw new NotImplementedException();
  }
}

}
