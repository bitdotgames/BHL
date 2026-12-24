using System;
using System.Collections.Generic;

namespace bhl
{

[System.Flags]
public enum FieldAttrib : byte
{
  None        = 0,
  Static      = 1,
}

public class FieldSymbol : VariableSymbol
{
  //NOTE: the result is the caller's: a getter which gives an object somebody else holds (a field
  //      of the native object, an item of a storage) retains it if it's refcounted, one which makes a
  //      value (a pooled holder) gives it as it is
  public delegate void FieldGetter(VM.ExecState exec, Val v, ref Val res, FieldSymbol fld);

  public delegate void FieldSetter(VM.ExecState exec, ref Val v, Val nv, FieldSymbol fld);

  public delegate void FieldRef(VM.ExecState exec, Val v, out Val res, FieldSymbol fld);

  //NOTE: for split-style bindings (declare types now, attach native delegates later):
  //      assign these to `getter`/`setter` in the declare phase for a field meant to be
  //      readable/writable, so the front-end's compile-time checks (getter==null /
  //      setter==null for VAR/VARW access on a ClassSymbolNative field, see
  //      antlr_proc.chain.cs) pass as today. They throw if ever actually invoked, which
  //      means the real getter/setter was never attached for this field
  public static readonly FieldGetter PendingGetter = (VM.ExecState exec, Val v, ref Val res, FieldSymbol fld) =>
    throw new Exception($"Getter not bound: real getter was never attached for field '{fld.name}'");

  public static readonly FieldSetter PendingSetter = (VM.ExecState exec, ref Val v, Val nv, FieldSymbol fld) =>
    throw new Exception($"Setter not bound: real setter was never attached for field '{fld.name}'");

  public FieldGetter getter;
  public FieldSetter setter;
  public FieldRef getref;

  protected byte _attribs = 0;

  public FieldAttrib attribs
  {
    get { return (FieldAttrib)_attribs; }
    set { _attribs = (byte)value; }
  }

  public FieldSymbol(Origin origin, string name, ProxyType type, FieldGetter getter = null, FieldSetter setter = null,
    FieldRef getref = null)
    : this(origin, name, 0, type, getter, setter, getref)
  {
  }

  public FieldSymbol(Origin origin, string name, FieldAttrib attribs, ProxyType type, FieldGetter getter = null,
    FieldSetter setter = null, FieldRef getref = null)
    : base(origin, name, type)
  {
    this.attribs = attribs;

    this.getter = getter;
    this.setter = setter;
    this.getref = getref;
  }

  public override void Sync(marshall.SyncContext ctx)
  {
    base.Sync(ctx);

    marshall.Marshall.Sync(ctx, ref _attribs);
  }
}

public class FieldSymbolScript : FieldSymbol
{
  new public const uint CLASS_ID = 9;

  //the slot of the field in an instance, set once its class is set up
  internal int _slot_idx = -1;
  public int slot_idx => _slot_idx;

  public FieldSymbolScript(Origin origin, string name, ProxyType type)
    : base(origin, name, type, null, null, null)
  {
    this.getter = Getter;
    this.setter = Setter;
  }

  //marshall factory version
  public FieldSymbolScript()
    : this(null, "", new ProxyType())
  {}

  void Getter(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
  {
    var m = (ValList)ctx.obj;
    v = m[_slot_idx];
    v._refc?.Retain();
  }

  void Setter(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld)
  {
    var lst = (ValList)ctx.obj;
    lst.ReplaceAt(_slot_idx, v);
  }

  public override uint ClassId()
  {
    return CLASS_ID;
  }
}

}
