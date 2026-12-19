using System;
using System.Collections.Generic;
using System.IO;
using bhl;
using Xunit;

// Coverage for ProjectConf's bindings_* fields (see proj_conf.cs)
public class TestBindingsConf
{
  static string MakeTempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "bhl_bindings_conf_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  [Fact]
  public void FieldsMakeOneEntry()
  {
    var proj = new ProjectConf();
    proj.bindings_sources.Add("somefile.cs");
    proj.Setup();
    proj.Setup();

    Assert.Single(proj.bindings);
    Assert.Single(proj.bindings[0].sources);
  }

  [Fact]
  public void NoBindingsLoadEmpty()
  {
    var proj = new ProjectConf();
    proj.Setup();

    Assert.Empty(proj.bindings);
    Assert.IsType<EmptyUserBindings>(proj.LoadBindings());
  }

  [Fact]
  public void NamedBindingsEntriesAreRejected()
  {
    var dir = MakeTempDir();
    try
    {
      string file = Path.Combine(dir, "bhl.proj");
      File.WriteAllText(file, @"{ ""bindings"" : [ { ""name"" : ""foo"", ""sources"" : [""./foo.cs""] } ] }");

      var e = Assert.ThrowsAny<Exception>(() => ProjectConf.ReadFromFile(file));
      Assert.Contains("use 'bindings_sources'", e.ToString());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void NoExplicitDllAutoDerivesOneUnderTmpDirForScripts()
  {
    var proj = new ProjectConf();
    proj.bindings_sources.Add("foo.bhl");
    proj.Setup();

    Assert.EndsWith(".bhc", proj.bindings_dll);
    Assert.StartsWith(proj.tmp_dir, proj.bindings_dll);
  }

  //NOTE: .cs sources without an explicit dll are read as is (see CsSourceBindings)
  [Fact]
  public void NoDllIsDerivedForCsSources()
  {
    var proj = new ProjectConf();
    proj.bindings_sources.Add("foo.cs");
    proj.Setup();

    Assert.Equal("", proj.bindings_dll);
  }

  // Sources have no dll to watch, so without them among the deps an edited
  // binding leaves every module cached against symbols that no longer exist (see tasks.compile.cs)
  [Fact]
  public void BindingSourcesAreCollectedAsFileDeps()
  {
    var dir = MakeTempDir();
    try
    {
      string src = Path.Combine(dir, "mybindings.cs").Replace('\\', '/');
      File.WriteAllText(src, "//native bindings");

      var proj = new ProjectConf();
      proj.bindings_sources.Add(src);
      proj.Setup();

      Assert.Contains(src, new List<string>(proj.CollectBindingsFileDeps()));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  // Generated bindings are usually listed by a glob ('autobind/*.cs'): each file it matches is a dep
  [Fact]
  public void GlobbedBindingSourcesAreCollectedAsFileDeps()
  {
    var dir = MakeTempDir();
    try
    {
      string a = Path.Combine(dir, "bind_a.cs").Replace('\\', '/');
      string b = Path.Combine(dir, "bind_b.cs").Replace('\\', '/');
      File.WriteAllText(a, "//native bindings");
      File.WriteAllText(b, "//native bindings");
      File.WriteAllText(Path.Combine(dir, "notes.txt"), "");

      var proj = new ProjectConf();
      proj.bindings_sources.Add(Path.Combine(dir, "*.cs"));
      proj.Setup();

      var deps = new List<string>(proj.CollectBindingsFileDeps());
      deps.Sort(StringComparer.Ordinal);

      Assert.Equal(new List<string> { a, b }, deps);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void ExplicitDllIsNotOverridden()
  {
    var proj = new ProjectConf();
    proj.bindings_sources.Add("foo.bhl");
    proj.bindings_dll = "my_custom_output.bhc";
    proj.Setup();

    Assert.EndsWith("my_custom_output.bhc", proj.bindings_dll);
  }
}
