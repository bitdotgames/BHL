using bhl;
using Xunit;

// A declared and never assigned value type holds the ZERO value, whichever encoding carries it -
// as C#'s default(T) does, and NOT what the type's creator makes of 'new X()' (a binding may well
// pick something else there: UnityBHL's Quaternion creator makes identity).
// A value type has no null to be, so the one kept in Val.obj needs default_init to say so
public class TestValueTypeDefault : BHL_TestBase
{
  //NOTE: kept in the Val's own numbers - zeroed slots are already its zero value, and its creator
  //      deliberately makes something else, so 'new Rot' and 'Rot r' must differ
  static void BindRot(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Rot",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.type = type; v._num4 = 1; }
    );
    cl.is_value_type = true;

    cl.Define(new FieldSymbol(new Origin(), "w", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld) { v.SetFlt(ctx._num4); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld) { ctx._num4 = v.num; }
    ));

    cl.Setup();
    ts.ns.Define(cl);
  }

  //NOTE: kept in Val.obj, as a Boxed bound one is - zeroed slots would leave it null, so it says
  //      what its zero is through default_init
  static void BindBox(Types ts)
  {
    var cl = new ClassSymbolNative(new Origin(), "Box",
      delegate(VM.ExecState exec, ref Val v, IType type) { v.SetObj(ValHolder<double>.New(), type); }
    );
    cl.is_value_type = true;
    cl.default_init = delegate(VM.ExecState exec, ref Val v, IType type)
    {
      v.SetObj(ValHolder<double>.New(), type);
    };

    cl.Define(new FieldSymbol(new Origin(), "n", ts.T("float"),
      delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld) { v.SetFlt(ValHolder<double>.Ref(ctx)); },
      delegate(VM.ExecState exec, ref Val ctx, Val v, FieldSymbol fld) { ValHolder<double>.MutableRef(ref ctx) = v.num; }
    ));

    cl.Setup();
    ts.ns.Define(cl);
  }

  //NOTE: the baseline - 'new X' runs the creator, which is the binding's business
  [Fact]
  public void NewRunsTheCreator()
  {
    var vm = MakeVM(@"
    func float test() {
      Rot r = new Rot
      return r.w
    }
    ", BindRot);
    Assert.Equal(1.0, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  //NOTE: as C#'s default(T) - not the creator's identity
  [Fact]
  public void DeclaredInlineValueTypeIsZero()
  {
    var vm = MakeVM(@"
    func float test() {
      Rot r
      return r.w
    }
    ", BindRot);
    Assert.Equal(0.0, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  //NOTE: the point of default_init - without it this read is a NullReferenceException, because a
  //      value type kept in Val.obj would have been left with no object at all
  [Fact]
  public void DeclaredBoxedValueTypeIsZeroAndNotNull()
  {
    var vm = MakeVM(@"
    func float test() {
      Box b
      return b.n
    }
    ", BindBox);
    Assert.Equal(0.0, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }
}
