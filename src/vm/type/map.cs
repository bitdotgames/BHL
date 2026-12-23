using System;
using System.Collections;
using System.Collections.Generic;

namespace bhl
{

public abstract class MapTypeSymbol : ClassSymbol
{
  public ProxyType key_type;
  public ProxyType val_type;

  public ClassSymbol enumerator_type = new ClassSymbolNative(new Origin(), "Enumerator");

  //marshall factory version
  public MapTypeSymbol()
    : base(null, null)
  {
  }

  public MapTypeSymbol(Origin origin, ProxyType key_type, ProxyType val_type)
    : base(origin, "[" + key_type + "]" + val_type)
  {
    this.key_type = key_type;
    this.val_type = val_type;
  }

  public MapTypeSymbol(Origin origin, string name, ProxyType key_type, ProxyType val_type)
    : base(origin, name)
  {
    this.key_type = key_type;
    this.val_type = val_type;
  }

  public override void Setup()
  {
    if(key_type.IsEmpty())
      throw new Exception("Invalid key type");
    if(val_type.IsEmpty())
      throw new Exception("Invalid value type");

    this.creator = BindCreateMap;

    DefineMembers();

    base.Setup();

    enumerator_type.Setup();
  }

  protected virtual void DefineMembers()
  {
    //NOTE: must be the first member of the class
    {
      var fn = new FuncSymbolNative(new Origin(), "Add", Types.Void, BindAdd,
        new FuncArgSymbol("key", key_type),
        new FuncArgSymbol("val", val_type)
      );
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "Remove", Types.Void, BindRemove,
        new FuncArgSymbol("key", key_type)
      );
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "Clear", Types.Void, BindClear);
      this.Define(fn);
    }

    {
      var vs = new FieldSymbol(new Origin(), "Count", Types.Int, BindGetCount, null);
      this.Define(vs);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "Contains", Types.Bool, BindContains,
        new FuncArgSymbol("key", key_type)
      );
      this.Define(fn);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "TryGet", new ProxyType(new TupleType(Types.Bool, val_type)),
        BindTryGet,
        new FuncArgSymbol("key", key_type)
      );
      this.Define(fn);
    }

    {
      //hidden system method not available directly
      var vs = new FieldSymbol(new Origin(), "$Enumerator", new ProxyType(enumerator_type), BindGetEnumerator, null);
      this.Define(vs);
    }

    {
      var vs = new FieldSymbol(new Origin(), "Next", Types.Bool, BindEnumeratorNext, null);
      enumerator_type.Define(vs);
    }

    {
      var fn = new FuncSymbolNative(new Origin(), "Current", new ProxyType(new TupleType(key_type, val_type)),
        BindEnumeratorCurrent);
      enumerator_type.Define(fn);
    }
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
    refs.Index(key_type);
    refs.Index(val_type);
  }

  void BindCreateMap(VM.ExecState exec, ref Val v, IType type)
  {
    MapCreate(exec, ref v);
  }

  void BindGetCount(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
  {
    v.SetNum(MapCount(ctx));
  }

  Coroutine BindAdd(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var val);
    stack.Pop(out var key);
    stack.Pop(out var map);

    MapSet(map, key, val);

    key._refc?.Release();
    val._refc?.Release();
    map._refc?.Release();
    return null;
  }

  Coroutine BindContains(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var key);
    ref var map = ref stack.Peek();

    bool yes = MapContainsKey(map, key);

    key._refc?.Release();
    map._refc?.Release();
    map = yes;
    return null;
  }

  Coroutine BindTryGet(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    ref var key = ref stack.Peek(1);
    ref var map = ref stack.Peek(2);

    bool yes = MapTryGet(map, key, out var val);

    key._refc?.Release();
    map._refc?.Release();
    if(yes)
      map = val;
    else
      map = new Val();
    key = yes;
    return null;
  }

  Coroutine BindRemove(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var key);
    stack.Pop(out var map);

    MapRemove(map, key);

    key._refc?.Release();
    map._refc?.Release();
    return null;
  }

  Coroutine BindClear(VM.ExecState exec, FuncArgsInfo args_info)
  {
    exec.stack.Pop(out var map);

    MapClear(map);

    map._refc?.Release();
    return null;
  }

  void BindGetEnumerator(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
  {
    v.SetObj(MapGetEnumerator(ctx), enumerator_type);
  }

  void BindEnumeratorNext(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
  {
    v.SetBool(MapEnumeratorNext(ctx));
  }

  Coroutine BindEnumeratorCurrent(VM.ExecState exec, FuncArgsInfo args_info)
  {
    var stack = exec.stack;

    stack.Pop(out var en);

    MapEnumeratorCurrent(en, out var key, out var val);

    stack.Push(val);
    stack.Push(key);

    en._refc?.Release();
    return null;
  }

  public abstract void MapCreate(VM.ExecState exec, ref Val map);
  public abstract int MapCount(Val map);
  //NOTE: the value is the caller's (it's retained), as the key and the value of MapEnumeratorCurrent are
  public abstract bool MapTryGet(Val map, Val key, out Val val);
  public abstract void MapSet(Val map, Val key, Val val);
  public abstract void MapRemove(Val map, Val key);
  public abstract bool MapContainsKey(Val map, Val key);
  public abstract void MapClear(Val map);
  public abstract IEnumerator MapGetEnumerator(Val map);
  public abstract bool MapEnumeratorNext(Val en);
  public abstract void MapEnumeratorCurrent(Val en, out Val key, out Val val);
}

public class GenericMapTypeSymbol : MapTypeSymbol, IEquatable<GenericMapTypeSymbol>, IEphemeralType
{
  public const uint CLASS_ID = 21;

  IEqualityComparer<Val> key_comparer;

  public GenericMapTypeSymbol(Origin origin, ProxyType key_type, ProxyType val_type)
    : base(origin, key_type, val_type)
  {
  }

  //marshall factory version
  public GenericMapTypeSymbol()
    : base()
  {
  }

  public override void Setup()
  {
    base.Setup();

    if(key_type.Get() is ClassSymbolNative cs)
      key_comparer = cs.GetNativeComparer() ?? key_comparer;
  }

  static ValMap AsMap(Val map)
  {
    var dict = map.obj as ValMap;
    if(map.obj != null && dict == null)
      throw new Exception("Not a ValMap: " + map.obj.GetType() + " under " + map.type);
    return dict;
  }

  public override void MapCreate(VM.ExecState exec, ref Val map)
  {
    var vlmap = ValMap.New(exec.vm);
    if(key_comparer != null)
    {
      //NOTE: we don't need to bother with restoring the original key comparer,
      //      it will be restored upon map reusage
      vlmap.KeyComparer = key_comparer;
    }

    map.SetObj(vlmap, this);
  }

  public override int MapCount(Val map)
  {
    return AsMap(map).Count;
  }

  public override IEnumerator MapGetEnumerator(Val map)
  {
    return AsMap(map).GetEnumerator();
  }

  public override bool MapEnumeratorNext(Val en)
  {
    return ((IEnumerator)en.obj).MoveNext();
  }

  public override void MapEnumeratorCurrent(Val en, out Val key, out Val val)
  {
    //NOTE: not IDictionaryEnumerator, its Key and Value box a Val on each entry
    var kv = ((IEnumerator<KeyValuePair<Val, Val>>)en.obj).Current;
    key = kv.Key;
    val = kv.Value;
    key._refc?.Retain();
    val._refc?.Retain();
  }

  public override bool MapTryGet(Val map, Val key, out Val val)
  {
    var dict = AsMap(map);
    if(!dict.TryGetValue(key, out val))
      return false;
    val._refc?.Retain();
    return true;
  }

  public override void MapSet(Val map, Val key, Val val)
  {
    //NOTE: a map can be written through a variable of a wider type ([any]any)
    if((key.type != key_type.Get() && !Types.IsStorableAs(key, key_type.Get())) ||
       (val.type != val_type.Get() && !Types.IsStorableAs(val, val_type.Get())))
      throw new Exception("Invalid map entry: '" + key.type?.GetName() + "' => '" + val.type?.GetName() + "' can't be stored in '" + GetName() + "'");
    var dict = AsMap(map);
    //NOTE: ReplaceAt manages ownership
    dict.ReplaceAt(key, val);
  }

  public override void MapRemove(Val map, Val key)
  {
    var dict = AsMap(map);
    dict.Remove(key);
  }

  public override bool MapContainsKey(Val map, Val key)
  {
    var dict = AsMap(map);
    return dict.ContainsKey(key);
  }

  public override void MapClear(Val map)
  {
    var dict = AsMap(map);
    dict.Clear();
  }

  public override uint ClassId()
  {
    return CLASS_ID;
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.SyncTypeRef(ctx, ref key_type);
    marshall.Marshall.SyncTypeRef(ctx, ref val_type);

    if(ctx.is_read)
    {
      name = "[" + key_type + "]" + val_type;

      //NOTE: once we have all members unmarshalled we should actually Setup() the instance
      Setup();
    }
  }

  public override bool Equals(object o)
  {
    if(!(o is GenericMapTypeSymbol))
      return false;
    return this.Equals((GenericMapTypeSymbol)o);
  }

  public bool Equals(GenericMapTypeSymbol o)
  {
    if(ReferenceEquals(o, null))
      return false;
    if(ReferenceEquals(this, o))
      return true;
    return key_type.Equals(o.key_type) &&
           val_type.Equals(o.val_type);
  }

  public override int GetHashCode()
  {
    return name.GetHashCode();
  }
}

//NOTE: a C# dictionary behind a map type: a script sees it as [K]V
public abstract class NativeMapTypeSymbol : MapTypeSymbol, IEquatable<NativeMapTypeSymbol>
{
  public NativeMapTypeSymbol(Origin origin, string name, ProxyType key_type, ProxyType val_type)
    : base(origin, name, key_type, val_type)
  {
  }

  //NOTE: defines the native map type unless it's already defined (e.g. by other bindings
  //      with the same types) and returns it, a defined one must be of the same K and V.
  //      The conversions to a Val give a value the caller owns: one which tracks a refcounted
  //      object retains it
  public static NativeMapTypeSymbol<K, V> DefineOnce<K, V>(
    Namespace ns, string name,
    Func<Val, K> val2key,
    Func<ProxyType, K, Val> key2val,
    Func<Val, V> val2native,
    Func<ProxyType, V, Val> native2val,
    ProxyType key_type,
    ProxyType val_type
  )
  {
    var defined = ns.Resolve(name);
    if(defined != null)
    {
      if(defined is NativeMapTypeSymbol<K, V> typed)
        return typed;
      throw new Exception($"'{name}' is already defined and it's not a native map of {typeof(K).Name} to {typeof(V).Name}");
    }

    var map = new NativeMapTypeSymbol<K, V>(new Origin(), name, val2key, key2val, val2native, native2val, key_type, val_type);
    map.Setup();
    ns.Define(map);
    return map;
  }

  //NOTE: the one for C# bindings sources read by the compiler (BHL_FRONT): no native types and conversions
  public static void DefineOnce(Namespace ns, string name, ProxyType key_type, ProxyType val_type)
  {
    DefineOnce<object, object>(ns, name, null, null, null, null, key_type, val_type);
  }

  //NOTE: making it sort of 'inherit' from the base GenericMapTypeSymbol
  protected override HashSet<IInstantiable> CollectAllRelatedTypesSet()
  {
    var related_types = new HashSet<IInstantiable>();
    related_types.Add(this);
    var map_type = new GenericMapTypeSymbol(new Origin(), key_type, val_type);
    map_type.Setup();
    related_types.Add(map_type);
    return related_types;
  }

  public override bool MapEnumeratorNext(Val en)
  {
    return ((IEnumerator)en.obj).MoveNext();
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
    if(!(o is NativeMapTypeSymbol))
      return false;
    return this.Equals((NativeMapTypeSymbol)o);
  }

  //NOTE: by the name as well, see NativeListTypeSymbol
  public bool Equals(NativeMapTypeSymbol o)
  {
    if(ReferenceEquals(o, null))
      return false;
    if(ReferenceEquals(this, o))
      return true;
    return name == o.name && key_type.Equals(o.key_type) && val_type.Equals(o.val_type);
  }

  public override int GetHashCode()
  {
    return name.GetHashCode();
  }
}

//NOTE: operates on IDictionary<K, V>
public class NativeMapTypeSymbol<K, V> : NativeMapTypeSymbol
{
  Func<Val, K> val2key;
  Func<ProxyType, K, Val> key2val;
  Func<Val, V> val2native;
  Func<ProxyType, V, Val> native2val;

  public NativeMapTypeSymbol(
    Origin origin, string name,
    Func<Val, K> val2key,
    Func<ProxyType, K, Val> key2val,
    Func<Val, V> val2native,
    Func<ProxyType, V, Val> native2val,
    ProxyType key_type,
    ProxyType val_type
  )
    : base(origin, name, key_type, val_type)
  {
    this.val2key = val2key;
    this.key2val = key2val;
    this.val2native = val2native;
    this.native2val = native2val;
  }

  static IDictionary<K, V> AsDict(Val map)
  {
    var dict = map.obj as IDictionary<K, V>;
    if(map.obj != null && dict == null)
      throw new Exception("Not an IDictionary<" + typeof(K).Name + ", " + typeof(V).Name + ">: " + map.obj.GetType().Name);
    return dict;
  }

  //NOTE: the script gets the C# dictionary itself
  public void SetMap(ref Val v, IDictionary<K, V> map)
  {
    v.SetObj(map, this);
  }

  //NOTE: copies a BHL map (a native dictionary or a BHL one) into a native dictionary kept by the
  //      caller, e.g. a field. It gets a new dictionary: the one it had is left as it was for
  //      whoever else holds it. null makes it default
  public void CopyTo<TMap>(Val src, ref TMap dst) where TMap : IDictionary<K, V>, new()
  {
    if(src.obj == null)
    {
      dst = default;
      return;
    }
    //NOTE: a map assigned to itself, always false for a struct
    if(!typeof(TMap).IsValueType && ReferenceEquals(src.obj, dst))
      return;
    dst = new TMap();
    CopyItems(src, dst);
  }

  //NOTE: the one for a map kept as IDictionary<K, V>: it gets a new Dictionary<K, V>, unless it holds
  //      a map of another class, which is refilled in place - how to make another one of it isn't known here
  public void CopyTo(Val src, ref IDictionary<K, V> dst)
  {
    if(src.obj == null)
    {
      dst = null;
      return;
    }
    if(ReferenceEquals(src.obj, dst))
      return;
    if(dst == null || dst.GetType() == typeof(Dictionary<K, V>))
      dst = new Dictionary<K, V>();
    else
      dst.Clear();
    CopyItems(src, dst);
  }

  void CopyItems(Val src, IDictionary<K, V> dst)
  {
    //NOTE: a native map of the same types gives its entries as they are, no conversion to a Val and back
    if(src.obj is IDictionary<K, V> native_src)
    {
      foreach(var kv in native_src)
        dst[kv.Key] = kv.Value;
      return;
    }

    var src_type = (MapTypeSymbol)src.type;
    var en = Val.NewObj(src_type.MapGetEnumerator(src), null);
    while(src_type.MapEnumeratorNext(en))
    {
      src_type.MapEnumeratorCurrent(en, out var key, out var val);
      dst[val2key(key)] = val2native(val);
      key.ReleaseData();
      val.ReleaseData();
    }
  }

  public override void MapCreate(VM.ExecState exec, ref Val map)
  {
    map.SetObj(new Dictionary<K, V>(), this);
  }

  public override int MapCount(Val map)
  {
    return AsDict(map).Count;
  }

  public override bool MapTryGet(Val map, Val key, out Val val)
  {
    if(!AsDict(map).TryGetValue(val2key(key), out var native))
    {
      val = default;
      return false;
    }
    val = native2val(val_type, native);
    return true;
  }

  public override void MapSet(Val map, Val key, Val val)
  {
    //NOTE: a map can be written through a variable of a wider type ([any]any)
    if((key.type != key_type.Get() && !Types.IsStorableAs(key, key_type.Get())) ||
       (val.type != val_type.Get() && !Types.IsStorableAs(val, val_type.Get())))
      throw new Exception("Invalid map entry: '" + key.type?.GetName() + "' => '" + val.type?.GetName() + "' can't be stored in '" + GetName() + "'");
    AsDict(map)[val2key(key)] = val2native(val);
  }

  public override void MapRemove(Val map, Val key)
  {
    AsDict(map).Remove(val2key(key));
  }

  public override bool MapContainsKey(Val map, Val key)
  {
    return AsDict(map).ContainsKey(val2key(key));
  }

  public override void MapClear(Val map)
  {
    AsDict(map).Clear();
  }

  public override IEnumerator MapGetEnumerator(Val map)
  {
    return AsDict(map).GetEnumerator();
  }

  public override void MapEnumeratorCurrent(Val en, out Val key, out Val val)
  {
    var kv = ((IEnumerator<KeyValuePair<K, V>>)en.obj).Current;
    key = key2val(key_type, kv.Key);
    val = native2val(val_type, kv.Value);
  }
}

}
