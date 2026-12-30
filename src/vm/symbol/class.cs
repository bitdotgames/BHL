using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace bhl
{

public abstract class ClassSymbol : Symbol, IInstantiable, IEnumerable<Symbol>
{
  public ClassSymbol super_class
  {
    get { return (ClassSymbol)_super_class.Get(); }
  }

  internal ProxyType _super_class;

  public TypeSet<InterfaceSymbol> implements = new TypeSet<InterfaceSymbol>();

  //contains mapping of implemented interface methods indices
  //to actual class methods indices:
  //  [IFoo][0=>3,1=>1,1=>0]
  //  [IBar][0=>2,1=>0]
  //sparse array indexed by InterfaceSymbol.type_id for O(1) dispatch
  internal FuncSymbol[][] _itable;
  internal FuncSymbol[] _vtable;

  HashSet<IInstantiable> related_types;

  //contains only 'local' members without taking into account inheritance
  internal SymbolsStorage members;

  //all 'flattened' members including all parents
  //NOTE: a constructor is a method under this name, which no member can take
  public const string CTOR_NAME = "new";

  internal Symbol[] _all_members;
  //the fields an instance of a script class stores, by their slot
  internal FieldSymbolScript[] _fields;

  // we want to prevent resolving of attributes and methods at some point
  // since they might collide with types. For example:
  // class Foo {
  //   a.A a <-- here attribute 'a' will prevent proper resolving of 'a.A' type
  // }
  // setting this attribute controls this behavior
  internal bool _resolve_only_decl_members = false;

  public VM.ClassCreator creator;

  public ClassSymbol(
    Origin origin,
    string name,
    VM.ClassCreator creator = null
  )
    : base(origin, name)
  {
    this.members = new SymbolsStorage(this);
    this._super_class = new ProxyType();

    this.creator = creator;
  }

  public void SetSuperClassAndInterfaces(ClassSymbol super_class, IList<InterfaceSymbol> implements = null)
  {
    if (super_class != null)
      _super_class = new ProxyType(super_class);

    if (implements != null && implements.Count > 0)
      SetImplementedInterfaces(implements);
  }

  //NOTE: only once the class is Setup we have valid members iterator
  public IEnumerator<Symbol> GetEnumerator()
  {
    if (_all_members != null)
      return ((IEnumerable<Symbol>)_all_members).GetEnumerator();
    return Enumerable.Empty<Symbol>().GetEnumerator();
  }

  IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

  public IScope GetFallbackScope()
  {
    return this.scope;
  }

  FuncNativeModuleIndexer GetNfuncIndex() => this.GetModule()?.nfunc_index;

  VarScopeIndexer GetGvarIndex() => this.GetModule()?.gvar_index;

  public string GetNativeStaticFieldGetFuncName(FieldSymbol fld)
  {
    return "$__" + ((Symbol)this).GetFullTypePath() + "_get_" + fld.name;
  }

  public string GetNativeStaticFieldSetFuncName(FieldSymbol fld)
  {
    return "$__" + ((Symbol)this).GetFullTypePath() + "_set_" + fld.name;
  }

  static public bool IsBinaryOp(string op)
  {
    if (op == "+")
      return true;
    else if (op == "-")
      return true;
    else if (op == "==")
      return true;
    else if (op == "!=")
      return true;
    else if (op == "*")
      return true;
    else if (op == "/")
      return true;
    else if (op == "%")
      return true;
    else if (op == ">")
      return true;
    else if (op == ">=")
      return true;
    else if (op == "<")
      return true;
    else if (op == "<=")
      return true;
    else
      return false;
  }

  public void Define(Symbol sym)
  {
    if (sym is FuncSymbol fs)
    {
      if (IsBinaryOp(fs.name))
        CheckBinaryOpOverload(fs);

      if (fs is FuncSymbolScript fss)
        this.GetModule()?.func_index.Index(fss);
      //NOTE: for now indexing at the module level only static native methods
      //      due to possible unavailability of module for 'generic classes'
      //      created on the fly (array, map)
      else if (fs is FuncSymbolNative fsn)
      {
        if(fs.attribs.HasFlag(FuncAttrib.Static))
          GetNfuncIndex()?.Index(fsn);
      }
    }
    else if (sym is FieldSymbol fld && fld.attribs.HasFlag(FieldAttrib.Static))
    {
#if (BHL_PARSER || UNITY_EDITOR)
      // if field is static we mark it as a reference type variable so that it will be
      // declared properly
      fld._is_ref_decl = true;
#endif
      if (this is ClassSymbolNative)
      {
        //let's create fake static get/set native functions
        var static_get = new FuncSymbolNative(
          new Origin(),
          GetNativeStaticFieldGetFuncName(fld), fld.type,
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            var res = new Val();
            fld.getter(null, null, ref res, fld);
            exec.stack.Push(res);
            return null;
          });
        GetNfuncIndex()?.Index(static_get);

        var static_set = new FuncSymbolNative(
          new Origin(),
          GetNativeStaticFieldSetFuncName(fld), fld.type,
          (VM.ExecState exec, FuncArgsInfo args_info) =>
          {
            Val ctx = null;
            exec.stack.Pop(out var val);
            fld.setter(null, ref ctx, val, fld);
            val._refc?.Release();
            return null;
          });
        GetNfuncIndex()?.Index(static_set);
      }
      else
        GetGvarIndex()?.Index(fld);
    }

    //NOTE: we don't check if there are any parent symbols with the same name,
    //      they will be checked once the class is finally setup
    members.Add(sym);
  }

  static void CheckBinaryOpOverload(FuncSymbol fs)
  {
    if (!fs.attribs.HasFlag(FuncAttrib.Static))
      throw new SymbolError(fs, "operator overload must be static");

    if (fs.GetTotalArgsNum() != 2)
      throw new SymbolError(fs, "operator overload must have exactly 2 arguments");

    if (fs.GetReturnType() == Types.Void)
      throw new SymbolError(fs, "operator overload return value can't be void");
  }

  public Symbol Resolve(string name)
  {
    var sym = DoResolve(name);
    if (_resolve_only_decl_members && (sym is VariableSymbol || sym is FuncSymbol))
      return null;
    return sym;
  }

  //NOTE: every symbol under this name, this class's own ahead of the ones it inherits. A name
  //      that isn't overloaded gives a single element list, as Resolve would
  public List<Symbol> ResolveAll(string name)
  {
    var res = members.FindAll(name);

    if(super_class != null)
      res.AddRange(super_class.ResolveAll(name));

    return res;
  }

  Symbol DoResolve(string name)
  {
    var sym = members.Find(name);
    if (sym != null)
      return sym;
    if (super_class != null)
    {
      var super_sym = super_class.Resolve(name);
      if (super_sym != null)
        return super_sym;
    }

    return null;
  }

  internal void SetImplementedInterfaces(IList<InterfaceSymbol> implements)
  {
    this.implements.Clear();
    foreach (var imp in implements)
      this.implements.Add(imp);
  }

  public virtual void Setup()
  {
    SetupInterfaceTable();

    SetupAllMembers();

    SetupVirtTable();
  }

  //NOTE: the method implementing an interface's. A name may carry several signatures and each
  //      slot wants its own, so resolving by name alone would answer them all with the first.
  //      The ordinary case resolves once and matches, and only an overloaded name collects
  //      candidates
  FuncSymbol FindImpl(FuncSymbol m)
  {
    if (Resolve(m.name) is FuncSymbol one && Types.Is(one.signature, m.signature))
      return one;

    foreach (var cand in ResolveAll(m.name))
    {
      if (cand is FuncSymbol cfs && Types.Is(cfs.signature, m.signature))
        return cfs;
    }

    return null;
  }

  //NOTE: the check that the class implements its interfaces as well: a slot needs the method
  void SetupInterfaceTable()
  {
    if (_itable != null)
      return;

    var itable = new FuncSymbol[0][];

    void Add(InterfaceSymbol ifs, InterfaceSymbol declared)
    {
      if (ifs.type_id < itable.Length && itable[ifs.type_id] != null)
        return;

      var methods = new FuncSymbol[ifs.members.Count];
      for (int i = 0; i < methods.Length; ++i)
      {
        var m = (FuncSymbol)ifs.members[i];
        methods[i] = FindImpl(m) ?? throw new SymbolError(this,
          "class '" + name + "' doesn't implement interface '" + declared.name + "' method '" + m + "'");
      }

      if (itable.Length <= ifs.type_id)
        Array.Resize(ref itable, ifs.type_id + 1);
      itable[ifs.type_id] = methods;
    }

    //the ones it declares go first, an error names one of them
    for (int i = 0; i < implements.Count; ++i)
    {
      foreach (var item in implements[i].GetAllRelatedTypesSet())
        Add((InterfaceSymbol)item, implements[i]);
    }

    //the ones it has from every class above it
    foreach (var item in GetAllRelatedTypesSet())
    {
      if (item is InterfaceSymbol ifs)
        Add(ifs, ifs);
    }

    _itable = itable;
  }

  void SetupAllMembers()
  {
    if (_all_members != null)
      return;

    var all_members = new SymbolsStorage(this);
    DoSetupMembers(this, all_members);

    _all_members = all_members.list.ToArray();

    //NOTE: a super class comes first, so an inherited field has the slot it has there
    var fields = new List<FieldSymbolScript>();
    for(int i = 0; i < _all_members.Length; ++i)
    {
      if(_all_members[i] is FieldSymbolScript fld && !fld.IsStatic())
      {
        fld._slot_idx = fields.Count;
        fields.Add(fld);
      }
    }
    _fields = fields.ToArray();
  }

  void DoSetupMembers(ClassSymbol curr_class, SymbolsStorage all_members)
  {
    var super_class = curr_class.super_class;
    if (super_class != null)
      DoSetupMembers(super_class, all_members);

    for (int i = 0; i < curr_class.members.Count; ++i)
    {
      var sym = curr_class.members[i];

      //for weird problems assert
      //if(sym is ITyped typed && typed.GetIType() == null)
      //  throw new SymbolError(sym, "type for member '"+sym.name+"' was not resolved in class '"+name+"'");

      //NOTE: we need to recalculate attribute index taking account all
      //      parent classes
      if (sym is IScopeIndexed si && !sym.IsStatic())
        si.scope_idx = all_members.Count;

      if (sym is FuncSymbolScript fss)
      {
        if (fss.attribs.HasFlag(FuncAttrib.Virtual))
        {
          if (fss._default_args_num > 0)
            throw new SymbolError(sym,
              "virtual methods are not allowed to have default arguments in class '" + name + "'");

          var vsym = new FuncSymbolVirtual(fss);
          vsym.AddOverride(curr_class, fss);
          all_members.Add(vsym);
        }
        else if (fss.attribs.HasFlag(FuncAttrib.Override))
        {
          if (fss._default_args_num > 0)
            throw new SymbolError(sym,
              "virtual methods are not allowed to have default arguments in class '" + name + "'");

          var vsym = all_members.Find(sym.name) as FuncSymbolVirtual;
          if (vsym == null)
            throw new SymbolError(sym, "no base virtual method to override in class '" + name + "'");

          vsym.AddOverride(curr_class, fss);
        }
        else if (fss.name == CTOR_NAME)
          //not inherited by name, it only takes a slot
          all_members.list.Add(fss);
        else
          all_members.Add(fss);
      }
      else
        all_members.Add(sym);
    }
  }

  void SetupVirtTable()
  {
    if (_vtable != null)
      return;

    _vtable = new FuncSymbol[_all_members.Length];

    for (int i = 0; i < _all_members.Length; ++i)
    {
      if (_all_members[i] is FuncSymbolVirtual fssv)
        _vtable[i] = fssv.GetTopOverride();
    }
  }

  public HashSet<IInstantiable> GetAllRelatedTypesSet()
  {
    if (related_types == null)
      related_types = CollectAllRelatedTypesSet();
    return related_types;
  }

  protected virtual HashSet<IInstantiable> CollectAllRelatedTypesSet()
  {
    var related_types = new HashSet<IInstantiable>();
    related_types.Add(this);
    if (super_class != null)
      related_types.UnionWith(super_class.GetAllRelatedTypesSet());
    for (int i = 0; i < implements.Count; ++i)
    {
      if (!related_types.Contains(implements[i]))
        related_types.UnionWith(implements[i].GetAllRelatedTypesSet());
    }

    return related_types;
  }
}

public class ClassSymbolScript : ClassSymbol
{
  public const uint CLASS_ID = 11;

  public ClassSymbolScript(Origin origin, string name)
    : base(origin, name)
  {
    this.creator = ClassCreator;
  }

  //marshall factory version
  public ClassSymbolScript()
    : this(null, null)
  {
  }

  //null if it's not a generic one
  internal List<TypeParamType> type_params;

  //NOTE: Stack inside of its own code is the same as Stack<T>
  public virtual List<ProxyType> GetTypeArgs()
  {
    return type_params?.ConvertAll(tp => new ProxyType(tp));
  }

  public virtual ClassSymbolScript GetGenericDecl()
  {
    return type_params != null ? this : null;
  }

  internal ClassSymbolScript WithTypeArgs(List<ProxyType> args)
  {
    for(int i = 0; i < args.Count; ++i)
      if(!type_params[i].Equals(args[i].Get()))
        return new GenericClassSymbol(this, args);
    return this;
  }

  //NOTE: Stack<T> used by the code of Stack<int> is Stack<int>
  internal virtual ClassSymbolScript ResolveOwnType(IType type)
  {
    return (ClassSymbolScript)type;
  }

  internal virtual IType GetFieldType(FieldSymbolScript fld)
  {
    return fld.type.Get();
  }

  //what a new instance starts with, a slot per field
  Val[] _defaults;
  //slots a native class makes a default for, on each instance
  int[] _native_defaults;

  void SetupDefaults()
  {
    var defaults = new Val[_fields.Length];
    var natives = new List<int>();
    for(int i = 0; i < _fields.Length; ++i)
    {
      var mtype = GetFieldType(_fields[i]);
      if(mtype is ClassSymbolNative cn && cn.default_init != null)
      {
        defaults[i].type = mtype;
        natives.Add(i);
      }
      else
        VM.InitDefaultVal(mtype, ref defaults[i]);
    }
    _native_defaults = natives.ToArray();
    //assigned last, it's the one checked
    _defaults = defaults;
  }

  void ClassCreator(VM.ExecState exec, ref Val instance, IType type)
  {
    MakeInstance(exec.vm, ref instance);
  }

  internal void MakeInstance(VM vm, ref Val instance)
  {
    //NOTE: object's raw data is a list
    var vl = ValList.New(vm);
    instance.SetObj(vl, this);

    if(_defaults == null)
      SetupDefaults();

    var defaults = _defaults;
    for(int i = 0; i < defaults.Length; ++i)
      vl.Add(defaults[i]);

    var natives = _native_defaults;
    for(int i = 0; i < natives.Length; ++i)
    {
      int idx = natives[i];
      var v = new Val();
      VM.InitDefaultVal(defaults[idx].type, ref v);
      vl[idx] = v;
    }
  }

  public override uint ClassId()
  {
    return CLASS_ID;
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
    refs.Index(_super_class);
    if(type_params != null)
      foreach(var tp in type_params)
        refs.Index(tp);
    refs.Index(members.list);
    refs.Index(implements);
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref name);
    marshall.Marshall.SyncTypeRef(ctx, ref _super_class);
    marshall.Marshall.Sync(ctx, ref members);
    marshall.Marshall.Sync(ctx, ref implements);
    marshall.Marshall.Sync(ctx, ref attrs);

    var tps = type_params?.ConvertAll(tp => new ProxyType(tp)) ?? new List<ProxyType>();
    marshall.Marshall.SyncTypeRefs(ctx, tps);
    if(ctx.is_read && tps.Count > 0)
      type_params = tps.ConvertAll(tp => (TypeParamType)tp.Get());
  }
}

public class ClassSymbolNative : ClassSymbol, INativeType
{
  //NOTE: for split-style bindings (declare types now, attach native implementation
  //      later via AttachNative()): assign this to `creator` in the declare phase for
  //      any class meant to be constructible from .bhl, so front-end compile-time checks
  //      (e.g. `creator == null` for `new X()`/`{...}`) pass as today; it throws if ever
  //      actually invoked, which means AttachNative() was never called for this class
  public static readonly VM.ClassCreator PendingCreator = (VM.ExecState exec, ref Val res, IType type) =>
    throw new Exception("Creator not bound: AttachNative() was not called for this class");

  //NOTE: during Setup() routine will be resolved
  ProxyType tmp_super_class;
  IList<ProxyType> tmp_implements;

  System.Type native_type;
  Func<Val, object> native_object_getter;
  IEqualityComparer<Val> native_comparer;

  //NOTE: opt in for a native class standing for a value - a Vector3 or a Color is never
  //      absent, so comparing one with null or reaching through it with '?.' is a mistake
  //      rather than a check, and the compiler says so instead of answering at runtime
  public bool is_value_type;

  //NOTE: makes the ZERO value of this type, for a variable which was declared and never assigned
  //      (VM.InitDefaultVal). Not the creator: that one builds what 'new X()' gives, which a
  //      binding may well choose to be something else - UnityBHL's Quaternion creator makes
  //      identity, while a declared one must stay (0,0,0,0) as C#'s default(Quaternion) is.
  //      Only a type which can't represent zero by zeroed Val slots needs it - one kept in Val.obj,
  //      where the slots would leave it null and a value type has no null to be. Called with a
  //      null exec: a default is made outside execution (an instance's fields, a hot reload)
  public VM.ClassCreator default_init;

  //NOTE: runs after 'creator': the callback pops its arguments and leaves the instance on the stack
  public FuncSymbolNative DefineCtor(FuncSymbolNative.Cb cb, params FuncArgSymbol[] args)
  {
    var ctor = new FuncSymbolNative(origin, CTOR_NAME, new ProxyType(this), cb, args);
    Define(ctor);
    return ctor;
  }

  public ClassSymbolNative(
    Origin origin,
    string name,
    VM.ClassCreator creator = null,
    System.Type native_type = null,
    Func<Val, object> native_object_getter = null,
    IEqualityComparer<Val> native_comparer = null
  )
    : this(
      origin, name,
      new ProxyType(), null,
      creator,
      native_type, native_object_getter,
      native_comparer
      )
  {
  }

  public ClassSymbolNative(
    Origin origin,
    string name,
    System.Type native_type,
    VM.ClassCreator creator = null,
    Func<Val, object> native_object_getter = null,
    IEqualityComparer<Val> native_comparer = null
  )
    : this(
      origin, name,
      new ProxyType(), null,
      creator,
      native_type, native_object_getter,
      native_comparer
      )
  {
  }

  public ClassSymbolNative(
    Origin origin,
    string name,
    IList<ProxyType> proxy_implements,
    VM.ClassCreator creator = null,
    System.Type native_type = null,
    Func<Val, object> native_object_getter = null,
    IEqualityComparer<Val> native_comparer = null
  )
    : this(
      origin, name,
      new ProxyType(), proxy_implements,
      creator,
      native_type, native_object_getter,
      native_comparer
      )
  {
  }

  public ClassSymbolNative(
    Origin origin,
    string name,
    ProxyType proxy_super_class,
    VM.ClassCreator creator = null,
    System.Type native_type = null,
    Func<Val, object> native_object_getter = null,
    IEqualityComparer<Val> native_comparer = null
  )
    : this(origin, name,
      proxy_super_class, null,
      creator,
      native_type, native_object_getter,
      native_comparer
      )
  {
  }

  public ClassSymbolNative(
    Origin origin,
    string name,
    ProxyType proxy_super_class,
    IList<ProxyType> proxy_implements,
    VM.ClassCreator creator = null,
    System.Type native_type = null,
    Func<Val, object> native_object_getter = null,
    IEqualityComparer<Val> native_comparer = null
  )
    : base(origin, name, creator)
  {
    this.tmp_super_class = proxy_super_class;
    this.tmp_implements = proxy_implements;
    this.native_type = native_type;
    this.native_object_getter = native_object_getter;
    this.native_comparer = native_comparer;
  }

  //for convenience
  public static implicit operator ProxyType(ClassSymbolNative s)
  {
    return new ProxyType(s);
  }

  public System.Type GetNativeType()
  {
    return native_type;
  }

  public object GetNativeObject(Val v)
  {
    return native_object_getter?.Invoke(v) ?? v.obj;
  }

  public IEqualityComparer<Val> GetNativeComparer()
  {
    return native_comparer;
  }

  //NOTE: for split-style bindings: attaches the real native implementation onto an
  //      already-declared class symbol. Only non-null arguments are applied, so callers
  //      can attach one piece at a time if needed. Must not be relied upon before the
  //      class has been declared (see PendingCreator for the `creator` case)
  public void AttachNative(
    VM.ClassCreator creator = null,
    System.Type native_type = null,
    Func<Val, object> native_object_getter = null,
    IEqualityComparer<Val> native_comparer = null
  )
  {
    if(creator != null)
      this.creator = creator;
    if(native_type != null)
      this.native_type = native_type;
    if(native_object_getter != null)
      this.native_object_getter = native_object_getter;
    if(native_comparer != null)
      this.native_comparer = native_comparer;
  }

  public override void Setup()
  {
    ResolveTmpSuperClassAndInterfaces(this);

    base.Setup();
  }

  static void ResolveTmpSuperClassAndInterfaces(ClassSymbolNative curr_class)
  {
    if (curr_class.tmp_super_class.IsEmpty() && curr_class.tmp_implements == null)
      return;

    ClassSymbol super_class = null;
    if (!curr_class.tmp_super_class.IsEmpty())
    {
      super_class = curr_class.tmp_super_class.Get() as ClassSymbol;
      if (super_class == null)
        throw new Exception("Parent class is not found: " + curr_class.tmp_super_class);

      //let's reset tmp member once it's resolved
      //NOTE: since ProxyType instances can be shared (interned) we must not
      //      Clear() the instance in-place, let's replace the reference instead
      curr_class.tmp_super_class = new ProxyType();
    }

    List<InterfaceSymbol> implements = null;
    if (curr_class.tmp_implements != null)
    {
      implements = new List<InterfaceSymbol>();
      foreach (var pi in curr_class.tmp_implements)
      {
        var iface = pi.Get() as InterfaceSymbol;
        if (iface == null)
          throw new Exception("Implemented interface not found: " + pi);
        implements.Add(iface);
      }

      //let's reset tmp member once it's resolved
      curr_class.tmp_implements = null;
    }

    if (super_class != null)
      ResolveTmpSuperClassAndInterfaces((ClassSymbolNative)super_class);

    curr_class.SetSuperClassAndInterfaces(super_class, implements);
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
    throw new NotImplementedException();
  }

  public override string ToString()
  {
    return "[native] " + base.ToString();
  }
}

}
