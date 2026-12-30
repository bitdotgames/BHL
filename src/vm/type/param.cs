using System;

namespace bhl
{

//NOTE: T of a generic function. It's only in signatures, for the callers of other modules: the code
//      of the function has 'any' instead of it
public class TypeParamType : IEphemeralType, IEquatable<TypeParamType>
{
  public const uint CLASS_ID = 25;

  public const string COMPARABLE = "comparable";
  public const string NEW = "new";
  //NOTE: it's a keyword, so it can't be the name of an interface
  public const string INTERFACE = "interface";

  string name;

  //position in the declaration
  int idx;
  public int Idx => idx;

  //empty if there's none
  string constraint = "";
  public string Constraint => constraint;

  //only if the constraint is INTERFACE
  ProxyType iface;
  public InterfaceSymbol Interface => iface?.Get() as InterfaceSymbol;

  public string ConstraintName => iface?.ToString() ?? constraint;

  public TypeParamType(string name, int idx, string constraint = "")
  {
    this.name = name;
    this.idx = idx;
    this.constraint = constraint;
  }

  public TypeParamType(string name, int idx, ProxyType iface)
    : this(name, idx, INTERFACE)
  {
    this.iface = iface;
  }

  //marshall factory version
  public TypeParamType()
  {
  }

  public string GetName()
  {
    return name;
  }

  public uint ClassId()
  {
    return CLASS_ID;
  }

  public void IndexTypeRefs(TypeRefIndex refs)
  {
    if(iface != null)
      refs.Index(iface);
  }

  public void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref name);
    marshall.Marshall.Sync(ctx, ref idx);
    marshall.Marshall.Sync(ctx, ref constraint);
    if(constraint == INTERFACE)
      marshall.Marshall.SyncTypeRef(ctx, ref iface);
  }

  public override bool Equals(object o)
  {
    return Equals(o as TypeParamType);
  }

  public bool Equals(TypeParamType o)
  {
    return !ReferenceEquals(o, null) && o.name == name && o.idx == idx && o.constraint == constraint && Equals(o.iface, iface);
  }

  public override int GetHashCode()
  {
    return name.GetHashCode();
  }

  public override string ToString()
  {
    return name;
  }
}

}
