using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using Xunit;

// A compiled file records Types.NativesFingerprint() of its bindings, the loader compares it
public class TestNativesFingerprint
{
  class Funcs : IUserBindings
  {
    string[] names;
    public Funcs(params string[] names) { this.names = names; }

    public void Register(Types ts)
    {
      foreach(var name in names)
        ts.ns.Define(new FuncSymbolNative(new Origin(), name, Types.Void, (VM.ExecState exec, FuncArgsInfo args_info) => null));
    }
  }

  static async Task<byte[]> Compile(IUserBindings bindings)
  {
    string dir = Path.Combine(Path.GetTempPath(), "bhl_natives_fp_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
      File.WriteAllText(Path.Combine(dir, "main.bhl"), "func test() { Foo() }\n");

      var proj = new ProjectConf();
      proj.src_dirs.Add(dir);
      proj.module_fmt = ModuleBinaryFormat.FMT_BIN;
      proj.result_file = Path.Combine(dir, "result.bin");
      proj.tmp_dir = Path.Combine(dir, "cache");
      proj.error_file = Path.Combine(dir, "error.log");
      proj.use_cache = false;
      proj.verbosity = 0;
      proj.Setup();

      var conf = new CompileConf();
      conf.ts = new Types();
      conf.logger = new Logger(0, new ConsoleLogger());
      conf.proj = proj;
      conf.files = BuildUtils.NormalizeFilePaths(new List<string> { Path.Combine(dir, "main.bhl") });
      conf.bindings = bindings;

      var result = await new CompilationExecutor().Exec(conf);
      Assert.Empty(result.errors);

      return File.ReadAllBytes(proj.result_file);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  static Types MakeTypes(IUserBindings bindings)
  {
    var ts = new Types();
    bindings.Register(ts);
    return ts;
  }

  [Fact]
  public async Task SameBindingsMatchAlsoOnceAModuleIsLoaded()
  {
    var bytes = await Compile(new Funcs("Foo", "Bar"));

    var ts = MakeTypes(new Funcs("Foo", "Bar"));
    var loader = new ModuleLoader(ts, new MemoryStream(bytes), strict_natives: true);

    var vm = new VM(ts, loader);
    Assert.True(vm.LoadModule("main"));
    //e.g. a hot reload
    new ModuleLoader(ts, new MemoryStream(bytes), strict_natives: true);
  }

  [Fact]
  public async Task AnotherRegistrationOrderThrowsOnlyIfAskedTo()
  {
    var bytes = await Compile(new Funcs("Foo", "Bar"));
    var ts = MakeTypes(new Funcs("Bar", "Foo"));

    //a warning
    new ModuleLoader(ts, new MemoryStream(bytes));

    var e = Assert.Throws<Exception>(() => new ModuleLoader(ts, new MemoryStream(bytes), strict_natives: true));
    Assert.Contains("other native bindings", e.Message);
  }

  [Fact]
  public void FingerprintFollowsSignatures()
  {
    Types Make(ProxyType ret, int default_args, params FuncArgSymbol[] args)
    {
      var ts = new Types();
      ts.ns.Define(new FuncSymbolNative(new Origin(), "Foo", FuncAttrib.None, ret, default_args, null, args));
      return ts;
    }

    uint fp = Make(Types.Void, 0, new FuncArgSymbol("a", Types.Int)).NativesFingerprint();
    Assert.Equal(fp, Make(Types.Void, 0, new FuncArgSymbol("b", Types.Int)).NativesFingerprint());
    Assert.NotEqual(fp, Make(Types.Void, 0, new FuncArgSymbol("a", Types.Float)).NativesFingerprint());
    Assert.NotEqual(fp, Make(Types.Int, 0, new FuncArgSymbol("a", Types.Int)).NativesFingerprint());
    Assert.NotEqual(fp, Make(Types.Void, 1, new FuncArgSymbol("a", Types.Int)).NativesFingerprint());
    Assert.NotEqual(fp, Make(Types.Void, 0, new FuncArgSymbol("a", Types.Int), new FuncArgSymbol("b", Types.Int)).NativesFingerprint());
  }

  //the compiler reads the sources, the host runs the compiled code: both must give the same
  [Fact]
  public void ReadSourcesGiveTheFingerprintOfTheCompiledOnes()
  {
    var read = new Types();
    new CsSourceBindings(new List<string>() { SamplePath() }).Register(read);

    var compiled = new Types();
    bhl.test_cs_bindings.SampleCsBindings.Register(compiled);

    Assert.Equal(compiled.NativesFingerprint(), read.NativesFingerprint());
  }

  static string SamplePath([System.Runtime.CompilerServices.CallerFilePath] string self = "")
  {
    return Path.Combine(Path.GetDirectoryName(self), "cs_bindings", "sample_bindings.cs");
  }

  [Fact]
  public void FingerprintFollowsFunctionsAndTheirOrder()
  {
    uint ab = MakeTypes(new Funcs("Foo", "Bar")).NativesFingerprint();
    Assert.Equal(ab, MakeTypes(new Funcs("Foo", "Bar")).NativesFingerprint());
    Assert.NotEqual(ab, MakeTypes(new Funcs("Bar", "Foo")).NativesFingerprint());
    Assert.NotEqual(ab, MakeTypes(new Funcs("Foo")).NativesFingerprint());
    Assert.NotEqual(ab, new Types().NativesFingerprint());
  }
}
