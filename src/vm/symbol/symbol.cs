using System;
using System.Collections.Generic;

namespace bhl
{

public struct SymbolAttr : marshall.IMarshallable
{
  //full path of the AttrSymbol it was checked against
  public string name;
  public Const[] args;

  public void Sync(marshall.SyncContext ctx)
  {
    marshall.Marshall.Sync(ctx, ref name);
    marshall.Marshall.Sync(ctx, ref args);
  }
}

//NOTE: declares an '@name(args)' attribute for scripts, native only for now
public class AttrSymbol : Symbol
{
  public ProxyType[] arg_types;

  public AttrSymbol(Origin origin, string name, params ProxyType[] arg_types)
    : base(origin, name)
  {
    this.arg_types = arg_types;
  }

  public override string ToString()
  {
    string buf = "@" + name + "(";
    for(int i = 0; i < arg_types.Length; ++i)
      buf += (i > 0 ? "," : "") + arg_types[i];
    return buf + ")";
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
}

public abstract class Symbol : INamed, ITypeRefIndexable, marshall.IMarshallableGeneric
{
  public string name;

  // All symbols know what scope contains them
  public IScope scope;

  // Information about origin where symbol is defined: file and line, parse tree
  public Origin origin;

  //null if there are none
  public List<SymbolAttr> attrs;

  protected void SyncAttrs(marshall.SyncContext ctx)
  {
    if(!ctx.is_read)
    {
      int count = attrs?.Count ?? 0;
      ctx.writer.BeginContainer(count);
      for(int i = 0; i < count; ++i)
      {
        var attr = attrs[i];
        marshall.Marshall.Sync(ctx, ref attr);
      }
      ctx.writer.EndContainer();
      return;
    }

    int size = ctx.reader.BeginContainer();
    if(size > 0)
      attrs = new List<SymbolAttr>(size);
    for(int i = 0; i < size; ++i)
    {
      var attr = new SymbolAttr();
      marshall.Marshall.Sync(ctx, ref attr);
      attrs.Add(attr);
    }
    ctx.reader.EndContainer();
  }

  public Symbol(Origin origin, string name)
  {
    this.origin = origin;
    this.name = name;
  }

  public string GetName()
  {
    return name;
  }

  public override string ToString()
  {
    return name;
  }

  public abstract uint ClassId();

  public abstract void IndexTypeRefs(TypeRefIndex refs);
  public abstract void Sync(marshall.SyncContext ctx);
}

}