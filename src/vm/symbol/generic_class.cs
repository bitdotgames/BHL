using System;
using System.Collections.Generic;

namespace bhl
{

//NOTE: Stack<int> of the declared Stack<T>: a type of its own with the members of the declaration
public class GenericClassSymbol : ClassSymbolScript, IEphemeralType, IEquatable<GenericClassSymbol>
{
  public new const uint CLASS_ID = 26;

  ProxyType decl;
  List<ProxyType> type_args = new List<ProxyType>();

  public GenericClassSymbol(ClassSymbolScript decl, List<ProxyType> type_args)
  {
    this.decl = new ProxyType(decl);
    this.type_args = type_args;
    Link();
  }

  //marshall factory version
  public GenericClassSymbol()
  {
  }

  public override List<ProxyType> GetTypeArgs()
  {
    return type_args;
  }

  public override ClassSymbolScript GetGenericDecl()
  {
    return decl.Get() as ClassSymbolScript;
  }

  //NOTE: the declaration may be not resolvable yet once it's read
  void Link()
  {
    var cs = GetGenericDecl();
    name = decl + "<" + string.Join(",", type_args) + ">";
    origin = cs.origin;
    scope = cs.scope;
    members = cs.members;
    implements = cs.implements;
  }

  public override void Setup()
  {
    if(_all_members != null)
      return;

    Link();
    var cs = GetGenericDecl();
    cs.Setup();
    _itable = cs._itable;
    _vtable = cs._vtable;
    _fields = cs._fields;
    _all_members = cs._all_members;
  }

  Dictionary<IType, ClassSymbolScript> own_types;

  internal override ClassSymbolScript ResolveOwnType(IType type)
  {
    if(type == GetGenericDecl())
      return this;

    own_types ??= new Dictionary<IType, ClassSymbolScript>();
    if(!own_types.TryGetValue(type, out var res))
    {
      res = (ClassSymbolScript)Generics.Substitute(type, Generics.GetClassTypeArgs(this));
      res.Setup();
      own_types.Add(type, res);
    }
    return res;
  }

  internal override IType GetFieldType(FieldSymbolScript fld)
  {
    var type = Generics.Substitute(fld.type.Get(), Generics.GetClassTypeArgs(this));
    (type as GenericClassSymbol)?.Setup();
    return type;
  }

  protected override HashSet<IInstantiable> CollectAllRelatedTypesSet()
  {
    var related_types = new HashSet<IInstantiable> { this };
    for(int i = 0; i < implements.Count; ++i)
      related_types.UnionWith(implements[i].GetAllRelatedTypesSet());
    return related_types;
  }

  public override uint ClassId()
  {
    return CLASS_ID;
  }

  public override void IndexTypeRefs(TypeRefIndex refs)
  {
    refs.Index(decl);
    refs.Index(type_args);
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.SyncTypeRef(ctx, ref decl);
    marshall.Marshall.SyncTypeRefs(ctx, type_args);
  }

  public override bool Equals(object o)
  {
    return Equals(o as GenericClassSymbol);
  }

  public bool Equals(GenericClassSymbol o)
  {
    if(ReferenceEquals(o, null))
      return false;
    if(ReferenceEquals(this, o))
      return true;
    if(!decl.Equals(o.decl) || type_args.Count != o.type_args.Count)
      return false;
    for(int i = 0; i < type_args.Count; ++i)
      if(!type_args[i].Equals(o.type_args[i]))
        return false;
    return true;
  }

  public override int GetHashCode()
  {
    return decl.GetHashCode() * 31 + type_args.Count;
  }
}

}
