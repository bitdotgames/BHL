using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using Xunit;

// A VM constructed before its bindings are known only gets types.modules mirrored into its own
// module registry once, at construction time (see VM's ctor in vm.cs). A native module registered
// onto types.modules afterward is invisible to it unless synced in via VM.RegisterModule(ModuleDeclared)
public class TestVMBindingsSync
{
  public const string ModName = "test_vm_sync_mod_7c2a";

  public class FakeModBindings : IUserBindings
  {
    public void Register(Types ts)
    {
      ts.RegisterModule(new ModuleDeclared(":" + ModName));
    }
  }

  static string MakeTempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "bhl_vm_bindings_sync_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  static async Task<(byte[] bytes, string dir)> CompileImporter()
  {
    var dir = MakeTempDir();
    File.WriteAllText(Path.Combine(dir, "importer.bhl"), $"import \":{ModName}\"\n");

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
    conf.files = BuildUtils.NormalizeFilePaths(new List<string> { Path.Combine(dir, "importer.bhl") });
    conf.bindings = new FakeModBindings();

    var executor = new CompilationExecutor();
    var result = await executor.Exec(conf);
    Assert.Empty(result.errors);

    return (File.ReadAllBytes(proj.result_file), dir);
  }

  [Fact]
  public async Task ImportOfPostConstructionBindingFailsWithoutSync()
  {
    var (bytes, dir) = await CompileImporter();
    try
    {
      var vm = new VM();
      var loader = new ModuleLoader(vm.types, new MemoryStream(bytes));
      new FakeModBindings().Register(vm.types);
      vm.Loader = loader;

      Assert.Throws<Exception>(() => vm.LoadModule("importer"));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public async Task ImportOfPostConstructionBindingSucceedsAfterSync()
  {
    var (bytes, dir) = await CompileImporter();
    try
    {
      var vm = new VM();
      var loader = new ModuleLoader(vm.types, new MemoryStream(bytes));
      new FakeModBindings().Register(vm.types);

      vm.RegisterModule(vm.types.FindRegisteredModule(":" + ModName));

      vm.Loader = loader;

      Assert.True(vm.LoadModule("importer"));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }
}
