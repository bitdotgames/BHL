using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using bhl.marshall;
using Xunit;

public class TestAttrs : BHL_TestBase
{
  static void BindAttrs(Types ts)
  {
    var en = new EnumSymbolScript(new Origin(), "Mode");
    ts.ns.Define(en);
    en.Define(new EnumItemSymbol(new Origin(), "Fast", 7));

    ts.ns.Define(new AttrSymbol(new Origin(), "export"));
    ts.ns.Define(new AttrSymbol(new Origin(), "range", ts.T("float"), ts.T("float")));
    ts.ns.Define(new AttrSymbol(new Origin(), "rpc", ts.T("string")));
    ts.ns.Define(new AttrSymbol(new Origin(), "mode", ts.T("Mode")));

    var ui = ts.ns.Nest("ui");
    ui.Define(new AttrSymbol(new Origin(), "hint", ts.T("string"), ts.T("bool")));
  }

  //what a runtime sees: the module after it went through the binary format
  ModuleDeclared Reload(string bhl)
  {
    var ms = new MemoryStream();
    Compile(bhl, BindAttrs).ToStream(ms);

    var ts = new Types();
    BindAttrs(ts);
    return ModuleDeclared.FromStream(ts, new MemoryStream(ms.ToArray()));
  }

  static string Dump(Symbol s)
  {
    if(s.attrs == null)
      return "";

    var items = new List<string>();
    foreach(var a in s.attrs)
    {
      var args = new List<string>();
      foreach(var arg in a.args)
        args.Add(arg.type == ConstType.STR ? "'" + arg.str + "'" : arg.type + ":" + arg.num.ToString(System.Globalization.CultureInfo.InvariantCulture));
      items.Add(a.name + "(" + string.Join(",", args) + ")");
    }
    return string.Join(" ", items);
  }

  [Fact]
  public void TestAllTargetsSurviveBinaryFormat()
  {
    string bhl = @"
    @export
    int gvar

    @mode(Mode.Fast)
    enum Kind { A = 1 }

    @rpc(""iface"")
    interface IFoo {
      @rpc(""imethod"")
      func int bar()
    }

    namespace game {
      @export @ui.hint(""tip"", true)
      class Unit {
        @range(-1, 2.5)
        float hp

        @rpc(""hit"")
        coro func Hit() { yield() }

        func NoAttrs() {}
      }
    }

    @rpc(""free"")
    func test() {}
    ";

    var m = Reload(bhl);

    Assert.Equal("export()", Dump(m.ns.Resolve("gvar")));
    Assert.Equal("mode(INT:7)", Dump(m.ns.Resolve("Kind")));
    Assert.Equal("rpc('free')", Dump(m.ns.Resolve("test")));

    var ifoo = (InterfaceSymbol)m.ns.Resolve("IFoo");
    Assert.Equal("rpc('iface')", Dump(ifoo));
    Assert.Equal("rpc('imethod')", Dump(ifoo.Resolve("bar")));

    var unit = (ClassSymbol)m.ns.ResolveSymbolByPath("game.Unit");
    Assert.Equal("export() ui.hint('tip',BOOL:1)", Dump(unit));
    Assert.Equal("range(INT:-1,FLT:2.5)", Dump(unit.Resolve("hp")));
    Assert.Equal("rpc('hit')", Dump(unit.Resolve("Hit")));
    Assert.Null(unit.Resolve("NoAttrs").attrs);
  }

  [Fact]
  public void TestEachOverloadKeepsItsOwn()
  {
    string bhl = @"
    @rpc(""int"")
    func foo(int a) {}

    func foo(string a) {}

    @rpc(""float"")
    func foo(float a) {}
    ";

    var all = Reload(bhl).ns.ResolveAll("foo");

    Assert.Equal(3, all.Count);
    Assert.Equal("rpc('int')", Dump(all[0]));
    Assert.Equal("", Dump(all[1]));
    Assert.Equal("rpc('float')", Dump(all[2]));
  }

  [Fact]
  public void TestModuleWithAttrsRuns()
  {
    string bhl = @"
    @rpc(""x"")
    func int test() { return 10 }
    ";

    var vm = MakeVM(bhl, BindAttrs);
    Assert.Equal(10, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  //NOTE: a runtime doesn't need the attributes declared, they are checked when compiling
  static string DumpLoaded(VM vm, string module, string path)
  {
    Assert.True(vm.LoadModule(module));
    return Dump((Symbol)vm.ResolveNamedByPath(path));
  }

  [Theory]
  [InlineData(ModuleBinaryFormat.FMT_BIN)]
  [InlineData(ModuleBinaryFormat.FMT_LZ4)]
  [InlineData(ModuleBinaryFormat.FMT_LZ4_CHUNKED)]
  public async Task TestAllFileFormats(ModuleBinaryFormat fmt)
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("a.bhl", "@rpc(\"a\")\nfunc int A() { return 1 }", ref files);
    NewTestFile("b.bhl", "class B {\n@range(1, 2)\nfloat hp\n}", ref files);

    var conf = MakeCompileConf(files, BindAttrs);
    conf.proj.module_fmt = fmt;
    //both modules in one chunk, so the first one doesn't end where its stream does
    conf.proj.lz4_chunk_size = 10 * 1024 * 1024;

    var ts = new Types();
    var vm = new VM(ts, new ModuleLoader(ts, await CompileFiles(conf)));

    Assert.Equal("range(INT:1,INT:2)", DumpLoaded(vm, "b", "B.hp"));
    Assert.Equal("rpc('a')", DumpLoaded(vm, "a", "A"));
    Assert.Equal(1, Execute(vm, "A").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestCachedModuleKeepsAttrs()
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("a.bhl", "@rpc(\"a\")\nfunc int A() { return 1 }", ref files);
    int bidx = NewTestFile("b.bhl", "import \"a\"\n@rpc(\"b\")\nfunc int B() { return A() }", ref files);

    await CompileFiles(new CompilationExecutor(), MakeCompileConf(files, BindAttrs, use_cache: true));

    //only the importer is recompiled, against a module coming from the cache
    File.WriteAllText(files[bidx], "import \"a\"\n@rpc(\"b2\")\nfunc int B() { return A() + 1 }");
    File.SetLastWriteTimeUtc(files[bidx], DateTime.UtcNow.AddSeconds(1));

    {
      var exec = new CompilationExecutor();
      var ts = new Types();
      var vm = new VM(ts, new ModuleLoader(ts, await CompileFiles(exec, MakeCompileConf(files, BindAttrs, use_cache: true))));
      Assert.Equal(1, exec.cache_hits);
      Assert.Equal(1, exec.cache_miss);
      Assert.Equal("rpc('a')", DumpLoaded(vm, "a", "A"));
      Assert.Equal("rpc('b2')", DumpLoaded(vm, "b", "B"));
      Assert.Equal(2, Execute(vm, "B").Stack.Pop().num);
    }
  }

  [Fact]
  public void TestUnknownAttr()
  {
    string bhl = @"
    @nope
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "attribute 'nope' not found",
      new PlaceAssert(bhl, @"
    @nope
-----^"
      )
    );
  }

  [Fact]
  public void TestWrongArgsNum()
  {
    string bhl = @"
    @range(1)
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "attribute 'range' expects 2 argument(s)",
      new PlaceAssert(bhl, @"
    @range(1)
-----^"
      )
    );
  }

  [Fact]
  public void TestWrongArgType()
  {
    string bhl = @"
    @rpc(10)
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "incompatible types: 'string' and 'int'",
      new PlaceAssert(bhl, @"
    @rpc(10)
---------^"
      )
    );
  }

  [Fact]
  public void TestArgMustBeConst()
  {
    string bhl = @"
    string name = ""x""

    @rpc(name)
    func test() {}
    ";

    AssertError<Exception>(
      delegate() { Compile(bhl, BindAttrs); },
      "attribute argument must be a constant",
      new PlaceAssert(bhl, @"
    @rpc(name)
---------^"
      )
    );
  }

  static List<string> WithAttr(ModuleLoader loader, string attr)
  {
    var modules = new List<string>();
    Assert.True(loader.TryFindModulesWithAttr(attr, modules));
    return modules;
  }

  [Theory]
  [InlineData(ModuleBinaryFormat.FMT_BIN)]
  [InlineData(ModuleBinaryFormat.FMT_LZ4_CHUNKED)]
  public async Task TestModulesAreFoundByAttrWithoutLoading(ModuleBinaryFormat fmt)
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("a.bhl", "@rpc(\"a\")\nfunc A() {}\n@export\nint gvar", ref files);
    NewTestFile("b.bhl", "namespace game {\n@ui.hint(\"tip\", true)\nclass B {\n@range(1, 2)\nfloat hp\n@rpc(\"hit\")\nfunc Hit() {}\n}\n}", ref files);
    NewTestFile("c.bhl", "interface IC {\n@export\nfunc int bar()\n}\n@mode(Mode.Fast)\nenum Kind { A = 1 }", ref files);
    //uses a class with attributes, has none of its own
    NewTestFile("d.bhl", "import \"b\"\nclass D : game.B {}\nfunc D1() {}", ref files);

    var conf = MakeCompileConf(files, BindAttrs);
    conf.proj.module_fmt = fmt;

    var loader = new ModuleLoader(new Types(), await CompileFiles(conf));

    Assert.True(loader.AttrsIndexed);
    Assert.Equal(new[] { "a", "b" }, WithAttr(loader, "rpc"));
    Assert.Equal(new[] { "a", "c" }, WithAttr(loader, "export"));
    Assert.Equal(new[] { "b" }, WithAttr(loader, "range"));
    Assert.Equal(new[] { "b" }, WithAttr(loader, "ui.hint"));
    Assert.Equal(new[] { "c" }, WithAttr(loader, "mode"));
    Assert.Empty(WithAttr(loader, "nope"));
    Assert.Equal(new[] { "export", "rpc" }, loader.Entries["a"].attrs);
    Assert.Null(loader.Entries["d"].attrs);
  }

  [Fact]
  public async Task TestCachedModulesStayInAttrsIndex()
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("a.bhl", "@rpc(\"a\")\nfunc int A() { return 1 }", ref files);
    int bidx = NewTestFile("b.bhl", "import \"a\"\n@export\nfunc int B() { return A() }", ref files);
    //nothing stale needs it: its symbols are not even materialized
    NewTestFile("c.bhl", "@mode(Mode.Fast)\nenum Kind { A = 1 }", ref files);

    await CompileFiles(new CompilationExecutor(), MakeCompileConf(files, BindAttrs, use_cache: true));

    File.WriteAllText(files[bidx], "import \"a\"\n@range(1, 2)\nfunc int B() { return A() + 1 }");
    File.SetLastWriteTimeUtc(files[bidx], DateTime.UtcNow.AddSeconds(1));

    {
      var exec = new CompilationExecutor();
      var loader = new ModuleLoader(new Types(), await CompileFiles(exec, MakeCompileConf(files, BindAttrs, use_cache: true)));
      Assert.Equal(2, exec.cache_hits);
      Assert.Equal(new[] { "a" }, WithAttr(loader, "rpc"));
      Assert.Equal(new[] { "b" }, WithAttr(loader, "range"));
      Assert.Equal(new[] { "c" }, WithAttr(loader, "mode"));
      Assert.Empty(WithAttr(loader, "export"));
    }
  }

  //the header as it was written before the index of attributes
  class HeaderV1 : IMarshallable
  {
    public class Entry : IMarshallable
    {
      public string name = "";
      public int blob;
      public int offset;
      public int len;

      public void Sync(SyncContext ctx)
      {
        Marshall.Sync(ctx, ref name);
        Marshall.Sync(ctx, ref blob);
        Marshall.Sync(ctx, ref offset);
        Marshall.Sync(ctx, ref len);
      }
    }

    public List<ModuleLoader.RequiredBinding> required_bindings = new List<ModuleLoader.RequiredBinding>();
    public List<ModuleLoader.Blob> blobs = new List<ModuleLoader.Blob>();
    public List<Entry> modules = new List<Entry>();

    public void Sync(SyncContext ctx)
    {
      Marshall.Sync(ctx, required_bindings);
      Marshall.Sync(ctx, blobs);
      Marshall.Sync(ctx, modules);
    }
  }

  async Task<MemoryStream> CompileWithAttrs()
  {
    CleanTestDir();
    var files = new List<string>();
    NewTestFile("a.bhl", "@rpc(\"a\")\nfunc int A() { return 1 }", ref files);
    NewTestFile("b.bhl", "func int B() { return 2 }", ref files);

    var ms = new MemoryStream();
    (await CompileFiles(MakeCompileConf(files, BindAttrs))).CopyTo(ms);
    ms.Position = 0;
    return ms;
  }

  static HeaderV1 ReadHeaderV1(Stream s)
  {
    var reader = new MsgPackDataReader(s);
    byte version = 0;
    reader.ReadU8(ref version);
    Assert.Equal(ModuleDeclared.FORMAT_VERSION, version);
    var header = new HeaderV1();
    Marshall.Sync(SyncContext.NewReader(reader), ref header);
    return header;
  }

  [Fact]
  public async Task TestFileWithAttrsIndexIsReadByOlderRuntime()
  {
    var ms = await CompileWithAttrs();

    var header = ReadHeaderV1(ms);

    Assert.Equal(2, header.modules.Count);
    Assert.Equal("a", header.modules[0].name);
    Assert.Equal("b", header.modules[1].name);
    //the modules start right where an older runtime stops reading the header
    long data_pos = ms.Position;
    ms.Position = 0;
    new ModuleLoader(new Types(), ms);
    Assert.Equal(data_pos, ms.Position);
  }

  [Fact]
  public async Task TestFileWithoutAttrsIndex()
  {
    var ms = await CompileWithAttrs();
    var header = ReadHeaderV1(ms);
    var data = new byte[ms.Length - ms.Position];
    ms.Read(data, 0, data.Length);

    //as an older compiler writes it
    var old = new MemoryStream();
    var w = new MsgPackDataWriter(old);
    w.WriteU8(ModuleDeclared.FORMAT_VERSION);
    Marshall.Sync(SyncContext.NewWriter(w), ref header);
    old.Write(data, 0, data.Length);
    Assert.True(old.Length < ms.Length);

    var ts = new Types();
    var loader = new ModuleLoader(ts, old);
    var vm = new VM(ts, loader);

    Assert.False(loader.AttrsIndexed);
    var modules = new List<string>();
    Assert.False(loader.TryFindModulesWithAttr("rpc", modules));
    Assert.Empty(modules);
    //and it works as before
    Assert.Equal("rpc('a')", DumpLoaded(vm, "a", "A"));
    Assert.True(vm.LoadModule("b"));
    Assert.Equal(2, Execute(vm, "B").Stack.Pop().num);
    CommonChecks(vm);
  }
}
