using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using bhl;
using bhl.marshall;
using Xunit;

public class TestMarshall : BHL_TestBase
{
  struct ItemV1 : IMarshallable
  {
    public int x;

    public void Sync(SyncContext ctx)
    {
      Marshall.Sync(ctx, ref x);
    }
  }

  struct ItemV2 : IMarshallable
  {
    public int x;
    public string tag;
    public List<int> nums;

    public void Sync(SyncContext ctx)
    {
      Marshall.Sync(ctx, ref x);
      Marshall.Sync(ctx, ref tag);
      Marshall.Sync(ctx, nums);
    }
  }

  class Shape : IMarshallable
  {
    public int x;

    public virtual void Sync(SyncContext ctx)
    {
      Marshall.Sync(ctx, ref x);
    }
  }

  class Circle : Shape
  {
  }

  [Fact]
  public void TestDerivedObjectCantBeWrittenAsItsBase()
  {
    var ctx = SyncContext.NewWriter(new MsgPackDataWriter(new MemoryStream()));

    var shape = new Shape();
    Marshall.Sync(ctx, ref shape);

    Shape circle = new Circle();
    var e = Assert.Throws<Error>(() => Marshall.Sync(ctx, ref circle));
    Assert.Equal(ErrorCode.TYPE_MISMATCH, e.code);
  }

  [Fact]
  public void TestFieldsFromNewerVersionAreSkipped()
  {
    var s = new MemoryStream();
    var wctx = SyncContext.NewWriter(new MsgPackDataWriter(s));
    var a = new ItemV2 { x = 1, tag = "a", nums = new List<int> { 10, 20 } };
    var b = new ItemV2 { x = 2, tag = "b", nums = new List<int>() };
    Marshall.Sync(wctx, ref a);
    Marshall.Sync(wctx, ref b);

    s.Position = 0;
    var rctx = SyncContext.NewReader(new MsgPackDataReader(s));
    var a1 = new ItemV1();
    var b1 = new ItemV1();
    Marshall.Sync(rctx, ref a1);
    Marshall.Sync(rctx, ref b1);

    Assert.Equal(1, a1.x);
    Assert.Equal(2, b1.x);
    Assert.Equal(s.Length, s.Position);
  }

  [Fact]
  public void TestFieldsMissingInOlderVersionKeepDefaults()
  {
    var s = new MemoryStream();
    var wctx = SyncContext.NewWriter(new MsgPackDataWriter(s));
    var a = new ItemV1 { x = 1 };
    var b = new ItemV1 { x = 2 };
    Marshall.Sync(wctx, ref a);
    Marshall.Sync(wctx, ref b);

    s.Position = 0;
    var rctx = SyncContext.NewReader(new MsgPackDataReader(s));
    var a2 = new ItemV2 { tag = "default", nums = new List<int>() };
    var b2 = new ItemV2 { tag = "default", nums = new List<int>() };
    Marshall.Sync(rctx, ref a2);
    Marshall.Sync(rctx, ref b2);

    Assert.Equal(1, a2.x);
    Assert.Equal("default", a2.tag);
    Assert.Empty(a2.nums);
    //the missing fields were not taken from what follows
    Assert.Equal(2, b2.x);
    Assert.Equal("default", b2.tag);
    Assert.Equal(s.Length, s.Position);
  }

  static byte[] ModuleBytes(out int fields)
  {
    var ms = new MemoryStream();
    var m = new ModuleDeclared("dummy");
    m.ns.Link(new Types().ns);
    m.ns.Define(new VariableSymbol(new Origin(), "foo", Types.Int));
    m.ToStream(ms, leave_open: true);

    var bytes = ms.ToArray();
    //the version, then the header of the container all the module's fields are in
    Assert.Equal(ModuleDeclared.FORMAT_VERSION, bytes[0]);
    Assert.Equal(0xdc, bytes[1]);
    fields = (bytes[2] << 8) | bytes[3];
    return bytes;
  }

  [Fact]
  public void TestModuleWithFieldFromNewerVersion()
  {
    var bytes = ModuleBytes(out int fields).ToList();
    bytes[3] = (byte)(fields + 1);
    //some integer
    bytes.Add(42);

    var m = ModuleDeclared.FromStream(new Types(), new MemoryStream(bytes.ToArray()));
    Assert.NotNull(m.ns.Resolve("foo"));
  }

  [Fact]
  public void TestModuleWithoutFieldAddedLater()
  {
    var bytes = ModuleBytes(out int fields).ToList();
    //the last field is the empty table of local variables
    Assert.Equal(0x90, bytes[bytes.Count - 1]);
    bytes[3] = (byte)(fields - 1);
    bytes.RemoveAt(bytes.Count - 1);

    var m = ModuleDeclared.FromStream(new Types(), new MemoryStream(bytes.ToArray()));
    Assert.NotNull(m.ns.Resolve("foo"));
  }

  [Fact]
  public void TestModuleOfOtherVersionIsRejected()
  {
    var bytes = ModuleBytes(out _);
    bytes[0] = (byte)(ModuleDeclared.FORMAT_VERSION + 1);

    var e = Assert.ThrowsAny<Exception>(() => ModuleDeclared.FromStream(new Types(), new MemoryStream(bytes)));
    Assert.Contains("Unsupported module format version", e.Message);
  }

  [Fact]
  public void TestSerializeModuleSymbols()
  {
    var s = new MemoryStream();
    {
      var ts = new Types();
      var m = new ModuleDeclared("dummy");

      var ns = m.ns;
      ns.Link(ts.ns);

      ns.Define(new VariableSymbol(new Origin(), "foo", Types.Int));

      ns.Define(new VariableSymbol(new Origin(), "bar", Types.String));

      ns.Define(new VariableSymbol(new Origin(), "wow", ns.TArr(Types.Bool)));

      ns.Define(new VariableSymbol(new Origin(), "hey", ns.TMap(Types.String, Types.Int)));

      var Test = new FuncSymbolScript(new Origin(),
        new FuncSignature(ns.T(Types.Int, Types.Float), Types.String, ns.TRef(Types.Int)), "Test", 1, 155);
      Test.Define(new FuncArgSymbol("s", Types.String));
      Test.Define(new FuncArgSymbol("a", Types.Int, is_ref: true));
      ns.Define(Test);

      var Make = new FuncSymbolScript(new Origin(),
        new FuncSignature(FuncSignatureAttrib.Coro, ns.TArr(Types.String), ns.T("Bar")), "Make", 3, 15);
      Make.Define(new FuncArgSymbol("bar", ns.T("Bar")));
      ns.Define(Make);

      var Foo = new ClassSymbolScript(new Origin(), "Foo");
      ns.Define(Foo);
      Foo.Define(new FieldSymbolScript(new Origin(), "Int", Types.Int));
      Foo.Define(new FuncSymbolScript(new Origin(), new FuncSignature(Types.Void), "Hey", 0, 3));

      var Bar = new ClassSymbolScript(new Origin(), "Bar");
      Bar.SetSuperClassAndInterfaces(Foo);
      ns.Define(Bar);
      Bar.Define(new FieldSymbolScript(new Origin(), "Float", Types.Float));
      Bar.Define(new FuncSymbolScript(new Origin(), new FuncSignature(ns.T(Types.Bool, Types.Bool), Types.Int), "What",
        1, 1));

      var Enum = new EnumSymbolScript(new Origin(), "Enum");
      Enum.TryAddItem(null, "Type1", 1);
      Enum.TryAddItem(null, "Type2", 2);
      ns.Define(Enum);

      m.ToStream(s, leave_open: true);
    }

    {
      var ts = new Types();

      s.Position = 0;
      var m = ModuleDeclared.FromStream(ts, s);

      //NOTE: right after un-marshalling module must be setup explicitly
      m.Setup(name => null);

      var ns = m.ns;

      Assert.Equal(9 + ts.ns.members.Count, ns.Count());
      Assert.Equal(9, ns.members.Count);

      var foo = (VariableSymbol)ns.Resolve("foo");
      AssertEqual(foo.name, "foo");
      Assert.Equal(foo.type.Get(), Types.Int);
      Assert.Equal(foo.scope, ns);
      Assert.Equal(0, foo.scope_idx);

      var bar = (VariableSymbol)ns.Resolve("bar");
      AssertEqual(bar.name, "bar");
      Assert.Equal(bar.type.Get(), Types.String);
      Assert.Equal(bar.scope, ns);
      Assert.Equal(1, bar.scope_idx);

      var wow = (VariableSymbol)ns.Resolve("wow");
      AssertEqual(wow.name, "wow");
      AssertEqual(wow.type.Get().GetName(), ns.TArr(Types.Bool).Get().GetName());
      Assert.Equal(((GenericArrayTypeSymbol)wow.type.Get()).item_type.Get(), Types.Bool);
      Assert.Equal(wow.scope, ns);
      Assert.Equal(2, wow.scope_idx);

      var hey = (VariableSymbol)ns.Resolve("hey");
      AssertEqual(hey.name, "hey");
      AssertEqual(hey.type.Get().GetName(), ns.TMap(Types.String, Types.Int).Get().GetName());
      Assert.Equal(((GenericMapTypeSymbol)hey.type.Get()).key_type.Get(), Types.String);
      Assert.Equal(hey.scope, ns);
      Assert.Equal(3, hey.scope_idx);

      var Test = (FuncSymbolScript)ns.Resolve("Test");
      AssertEqual(Test.name, "Test");
      Assert.False(Test.attribs.HasFlag(FuncAttrib.Coro));
      Assert.Equal(Test.scope, ns);
      AssertEqual(ns.TFunc(ns.T(Types.Int, Types.Float), Types.String, ns.TRef(Types.Int)).ToString(),
        Test.signature.ToString());
      Assert.Equal(1, Test.default_args_num);
      Assert.Equal(2, Test.local_vars_num);
      Assert.Equal(155, Test.ip_addr);
      Assert.Equal(4, Test.scope_idx);
      Assert.Equal(2, Test.GetTotalArgsNum());
      AssertEqual("s", Test.GetArg(0).name);
      Assert.False(Test.GetArg(0).is_ref);
      Assert.Equal(Types.String, Test.GetArg(0).type.Get());
      AssertEqual("a", Test.GetArg(1).name);
      Assert.True(Test.GetArg(1).is_ref);
      Assert.Equal(Types.Int, Test.GetArg(1).type.Get());

      var Make = (FuncSymbolScript)ns.Resolve("Make");
      AssertEqual(Make.name, "Make");
      Assert.True(Make.attribs.HasFlag(FuncAttrib.Coro));
      Assert.Equal(Make.scope, ns);
      Assert.Single(Make.signature.arg_types);
      Assert.Equal(1, Make.GetTotalArgsNum());
      AssertEqual("bar", Make.GetArg(0).name);
      Assert.False(Make.GetArg(0).is_ref);
      Assert.Equal(ns.T("Bar").Get(), Make.GetArg(0).type.Get());
      AssertEqual(ns.TArr(Types.String).Get().GetName(), Make.GetReturnType().GetName());
      Assert.Equal(ns.T("Bar").Get(), Make.signature.arg_types[0].Get());
      Assert.Equal(3, Make.default_args_num);
      Assert.Equal(1, Make.local_vars_num);
      Assert.Equal(15, Make.ip_addr);
      Assert.Equal(5, Make.scope_idx);

      var Foo = (ClassSymbolScript)ns.Resolve("Foo");
      Assert.Equal(Foo.scope, ns);
      Assert.True(Foo.super_class == null);
      AssertEqual(Foo.name, "Foo");
      Assert.Equal(2, Foo.Count());
      var Foo_Int = Foo.Resolve("Int") as FieldSymbolScript;
      Assert.Equal(Foo_Int.scope, Foo);
      AssertEqual(Foo_Int.name, "Int");
      Assert.Equal(Foo_Int.type.Get(), Types.Int);
      Assert.Equal(0, Foo_Int.scope_idx);
      var Foo_Hey = Foo.Resolve("Hey") as FuncSymbolScript;
      Assert.Equal(Foo_Hey.scope, Foo);
      AssertEqual(Foo_Hey.name, "Hey");
      Assert.Equal(Foo_Hey.GetReturnType(), Types.Void);
      Assert.Equal(0, Foo_Hey.default_args_num);
      Assert.Equal(0, Foo_Hey.local_vars_num);
      Assert.Equal(3, Foo_Hey.ip_addr);
      Assert.Equal(1, Foo_Hey.scope_idx);

      var Bar = (ClassSymbolScript)ns.Resolve("Bar");
      Assert.Equal(Bar.scope, ns);
      Assert.Equal(Bar.super_class, Foo);
      AssertEqual(Bar.name, "Bar");
      Assert.Equal(2 /*from parent*/ + 2, Bar.Count());
      var Bar_Float = Bar.Resolve("Float") as FieldSymbolScript;
      Assert.Equal(Bar_Float.scope, Bar);
      AssertEqual(Bar_Float.name, "Float");
      Assert.Equal(Bar_Float.type.Get(), Types.Float);
      Assert.Equal(2, Bar_Float.scope_idx);
      var Bar_What = Bar.Resolve("What") as FuncSymbolScript;
      AssertEqual(Bar_What.name, "What");
      AssertEqual(Bar_What.GetReturnType().GetName(), ns.T(Types.Bool, Types.Bool).Get().GetName());
      Assert.Equal(Bar_What.signature.arg_types[0].Get(), Types.Int);
      Assert.Equal(1, Bar_What.default_args_num);
      Assert.Equal(0, Bar_What.local_vars_num);
      Assert.Equal(1, Bar_What.ip_addr);

      var Enum = (EnumSymbolScript)ns.Resolve("Enum");
      Assert.Equal(Enum.scope, ns);
      AssertEqual(Enum.name, "Enum");
      Assert.Equal(2, Enum.Count());
      Assert.Equal(((EnumItemSymbol)Enum.Resolve("Type1")).owner, Enum);
      Assert.Equal(Enum.Resolve("Type1").scope, Enum);
      Assert.Equal(1, ((EnumItemSymbol)Enum.Resolve("Type1")).val);
      Assert.Equal(((EnumItemSymbol)Enum.Resolve("Type2")).owner, Enum);
      Assert.Equal(Enum.Resolve("Type2").scope, Enum);
      Assert.Equal(2, ((EnumItemSymbol)Enum.Resolve("Type2")).val);
    }
  }

  [Fact]
  public void TestSerializeModuleSymbolsTypeEdgeCase()
  {
    var s = new MemoryStream();
    {
      var ts = new Types();
      var m = new ModuleDeclared("dummy");

      var ns = m.ns;
      ns.Link(ts.ns);

      var Test = new FuncSymbolScript(new Origin(),
        new FuncSignature(ns.T(Types.Int, Types.Float), Types.String, ns.TRef(Types.Int)), "Test", 1, 155);
      Test.Define(new FuncArgSymbol("s", Types.String));
      Test.Define(new FuncArgSymbol("a", Types.Int, is_ref: true));
      ns.Define(Test);

      m.ToStream(s, leave_open: true);
    }

    {
      var ts = new Types();

      s.Position = 0;
      var m = ModuleDeclared.FromStream(ts, s);

      //NOTE: right after un-marshalling module must be setup explicitly
      m.Setup(name => null);

      var ns = m.ns;

      Assert.Equal(1 + ts.ns.members.Count, ns.Count());
      Assert.Equal(1, ns.members.Count);

      var Test = (FuncSymbolScript)ns.Resolve("Test");
      AssertEqual(Test.name, "Test");
      Assert.False(Test.attribs.HasFlag(FuncAttrib.Coro));
      Assert.Equal(Test.scope, ns);
      AssertEqual(ns.TFunc(ns.T(Types.Int, Types.Float), Types.String, ns.TRef(Types.Int)).ToString(),
        Test.signature.ToString());
      Assert.Equal(1, Test.default_args_num);
      Assert.Equal(2, Test.local_vars_num);
      Assert.Equal(155, Test.ip_addr);
      Assert.Equal(0, Test.scope_idx);
      Assert.Equal(2, Test.GetTotalArgsNum());
      AssertEqual("s", Test.GetArg(0).name);
      Assert.False(Test.GetArg(0).is_ref);
      Assert.Equal(Types.String, Test.GetArg(0).type.Get());
      AssertEqual("a", Test.GetArg(1).name);
      Assert.True(Test.GetArg(1).is_ref);
      Assert.Equal(Types.Int, Test.GetArg(1).type.Get());
    }
  }

  //NOTE: symbols and types which are never written into a compiled module, native ones come from bindings
  static readonly HashSet<Type> NOT_PERSISTED = new HashSet<Type>()
  {
    typeof(AttrSymbol),
    typeof(ClassSymbolNative),
    typeof(EnumSymbolNative),
    typeof(FieldSymbol),
    typeof(FuncSymbolNative),
    typeof(FuncSymbolVirtual),
    typeof(InterfaceSymbolNative),
    typeof(LambdaSymbol),
    typeof(NativeListTypeSymbol<>),
    typeof(NativeMapTypeSymbol<,>),
    //NOTE: 'null' is written by its name, 'var' is resolved before
    typeof(NullSymbol),
    typeof(VarSymbol),
  };

  [Fact]
  public void TestClassIdCreatesTheSameClass()
  {
    //NOTE: a class written with its ClassId() is read back by the factory: a subclass not overriding
    //      ClassId() would be read as its base, a class missing in the factory fails only on loading
    var factory = new SymbolFactory(new Types(), null);
    var persisted = typeof(VM).Assembly.GetTypes()
      .Where(t => typeof(IMarshallableGeneric).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
      .Where(t => !NOT_PERSISTED.Contains(t.IsGenericType ? t.GetGenericTypeDefinition() : t))
      .ToList();

    Assert.NotEmpty(persisted);
    foreach(var t in persisted)
    {
      var ctor = t.GetConstructor(Type.EmptyTypes);
      Assert.True(ctor != null, $"{t.Name} has no default constructor, the factory can't create it");
      var obj = (IMarshallableGeneric)ctor.Invoke(null);
      var created = factory.CreateById(obj.ClassId());
      Assert.True(created?.GetType() == t, $"{t.Name} has class id {obj.ClassId()} but the factory creates {created?.GetType().Name ?? "nothing"}");
    }
  }

  [Fact]
  public void TestTypeRefsOfTypesReferringToEachOther()
  {
    string bhl = @"
    class Foo {
      []Foo kids
      func(Foo, []func(Foo)) cb
      [string]Foo by_name
      int n
    }

    func int test()
    {
      Foo f = {n: 1}
      f.kids = [{n: 10}, {n: 20}]
      f.by_name = [[""a"", {n: 100}]]
      int sum = 0
      f.cb = func(Foo x, []func(Foo) more) { sum += x.n }
      f.cb(f.kids[1], [])
      return sum + f.kids[0].n + f.by_name[""a""].n + f.n
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(131, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }
}
