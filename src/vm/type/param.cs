using System;

namespace bhl
{

//NOTE: T of a generic function. It's only in signatures, for the callers of other modules: the code
//      of the function has 'any' instead of it
public class TypeParamType : IEphemeralType, IEquatable<TypeParamType>
{
  public const uint CLASS_ID = 25;

  string name;

  public TypeParamType(string name)
  {
    this.name = name;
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
  }

  public void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref name);
  }

  public override bool Equals(object o)
  {
    return Equals(o as TypeParamType);
  }

  public bool Equals(TypeParamType o)
  {
    return !ReferenceEquals(o, null) && o.name == name;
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
