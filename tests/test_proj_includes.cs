using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using bhl;
using Xunit;

// Coverage for ProjectConf.includes - folding a "library" bhl.proj's src_dirs/bindings/
// inc_dirs into the including project (see ProjectConf.ExpandIncludes).
public class TestProjIncludes
{
  static string MakeTempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "bhl_proj_includes_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  static string WriteFile(string path, string content)
  {
    Directory.CreateDirectory(Path.GetDirectoryName(path));
    File.WriteAllText(path, content);
    return path;
  }

  static string WriteScriptedBinding(string path, string decl_name, string version)
  {
    return WriteFile(path, $@"
import "":std:symbols""
func string,string BindingInfo() {{
  return ""{decl_name}"", ""{version}""
}}
func RegisterBindings(std.symbols.Types types) {{
}}
");
  }

  static ProjectConf MakeProj(string dir)
  {
    var proj = new ProjectConf();
    proj.proj_file = Path.Combine(dir, "bhl.proj");
    proj.tmp_dir = Path.Combine(dir, "tmp");
    Directory.CreateDirectory(proj.tmp_dir);
    proj.use_cache = false;
    return proj;
  }

  [Fact]
  public void IncludeExpandsSrcDirsAndBindings()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      Directory.CreateDirectory(Path.Combine(lib_dir, "scripts"));
      WriteScriptedBinding(Path.Combine(lib_dir, "bindings.bhl"), "unity", "1.0.0");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""src_dirs"": [""./scripts""], ""bindings"": [{ ""name"": ""unity"", ""sources"": [""./bindings.bhl""] }] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Single(proj.src_dirs);
      Assert.Equal(BuildUtils.NormalizeFilePath(Path.Combine(lib_dir, "scripts")), proj.src_dirs[0]);

      Assert.Single(proj.bindings);
      Assert.Equal("unity", proj.bindings[0].name);
      Assert.Equal(BuildUtils.NormalizeFilePath(Path.Combine(lib_dir, "bindings.bhl")), proj.bindings[0].sources[0]);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  //NOTE: a library declaring a name owns its modules' identity - see
  //      aidocs/architecture/module-identity.md
  [Fact]
  public void NamedLibraryPrefixesItsModules()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteFile(Path.Combine(lib_dir, "util.bhl"), "func int Util() { return 1 }");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""name"": ""mylib"", ""src_dirs"": [""./""] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Equal("mylib/util",
        proj.inc_path.FilePath2ModuleName(Path.Combine(lib_dir, "util.bhl")));

      //NOTE: reachable by the library's name, and only by it
      Assert.NotNull(proj.inc_path.TryIncludePaths("mylib/util"));
      Assert.Null(proj.inc_path.TryIncludePaths("util"));

      //NOTE: a leading separator is tolerated for a plain dir, so it must be here too
      Assert.NotNull(proj.inc_path.TryIncludePaths("/mylib/util"));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  //NOTE: the whole point - identity must not depend on how the consumer spelled inc_dirs
  [Fact]
  public void NamedLibraryKeepsItsNamesWhateverTheConsumerIncludes()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteFile(Path.Combine(lib_dir, "util.bhl"), "func int Util() { return 1 }");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""name"": ""mylib"", ""src_dirs"": [""./""] }");

      //NOTE: the consumer points an inc_dir straight into the library's own tree
      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.inc_dirs.Add(lib_dir);
      proj.Setup();

      Assert.Equal("mylib/util",
        proj.inc_path.FilePath2ModuleName(Path.Combine(lib_dir, "util.bhl")));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  //NOTE: two libraries shipping the same filename is exactly what positional naming couldn't do
  [Fact]
  public void TwoNamedLibrariesMayShareAFileName()
  {
    var dir = MakeTempDir();
    try
    {
      foreach(var lib in new string[] { "A", "B" })
      {
        var lib_dir = Path.Combine(dir, lib);
        WriteFile(Path.Combine(lib_dir, "util.bhl"), "func int Util() { return 1 }");
        WriteFile(Path.Combine(lib_dir, "bhl.proj"),
          @"{ ""name"": ""lib" + lib + @""", ""src_dirs"": [""./""] }");
      }

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "A", "bhl.proj"));
      proj.includes.Add(Path.Combine(dir, "B", "bhl.proj"));
      proj.Setup();

      Assert.Equal("libA/util",
        proj.inc_path.FilePath2ModuleName(Path.Combine(dir, "A", "util.bhl")));
      Assert.Equal("libB/util",
        proj.inc_path.FilePath2ModuleName(Path.Combine(dir, "B", "util.bhl")));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void TwoLibrariesClaimingOneNameIsRejected()
  {
    var dir = MakeTempDir();
    try
    {
      foreach(var lib in new string[] { "A", "B" })
      {
        var lib_dir = Path.Combine(dir, lib);
        WriteFile(Path.Combine(lib_dir, "util.bhl"), "func int Util() { return 1 }");
        WriteFile(Path.Combine(lib_dir, "bhl.proj"),
          @"{ ""name"": ""same"", ""src_dirs"": [""./""] }");
      }

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "A", "bhl.proj"));
      proj.includes.Add(Path.Combine(dir, "B", "bhl.proj"));

      var err = Assert.Throws<Exception>(() => proj.Setup());
      Assert.Contains("declared by two projects", err.Message);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  //NOTE: a named library's src_dirs are already on the include path under its name, so its
  //      inc_dirs are redundant and actively harmful - they'd carry its name onto whatever
  //      they cover, and their presence suppresses the including project's src_dirs fallback
  [Fact]
  public void NamedLibraryMayNotDeclareIncDirs()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteFile(Path.Combine(lib_dir, "util.bhl"), "func int Util() { return 1 }");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""name"": ""mylib"", ""src_dirs"": [""./""], ""inc_dirs"": [""./""] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));

      var err = Assert.Throws<Exception>(() => proj.Setup());
      Assert.Contains("declares both 'name' and 'inc_dirs'", err.Message);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  //NOTE: without a name, inc_dirs is how a library made its files addressable - still allowed
  [Fact]
  public void UnnamedLibraryMayStillDeclareIncDirs()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteFile(Path.Combine(lib_dir, "util.bhl"), "func int Util() { return 1 }");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""src_dirs"": [""./""], ""inc_dirs"": [""./""] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Equal("util", proj.inc_path.FilePath2ModuleName(Path.Combine(lib_dir, "util.bhl")));
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeResolvesPathsRelativeToIncludedFileNotProjFile()
  {
    var dir = MakeTempDir();
    try
    {
      //NOTE: the library's bhl.proj lives in a DIFFERENT dir than the consumer's bhl.proj,
      //      to prove its own relative paths resolve against itself, not proj_file
      var lib_dir = Path.Combine(dir, "pkg");
      Directory.CreateDirectory(Path.Combine(lib_dir, "sub"));
      WriteFile(Path.Combine(lib_dir, "bhl.proj"), @"{ ""src_dirs"": [""./sub""] }");

      var proj = MakeProj(Path.Combine(dir, "consumer"));
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Equal(BuildUtils.NormalizeFilePath(Path.Combine(lib_dir, "sub")), proj.src_dirs[0]);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void RelativeIncludePathResolvesAgainstProjFile()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg", "bhl.proj"), @"{ ""bindings"": [{ ""name"": ""rel"" }] }");

      var proj = MakeProj(dir);
      proj.includes.Add("./pkg/bhl.proj");
      proj.Setup();

      Assert.Single(proj.bindings);
      Assert.Equal("rel", proj.bindings[0].name);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithWildcardResolvesSingleMatch()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg@1.2.3", "bhl.proj"), @"{ ""bindings"": [{ ""name"": ""wild"" }] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "pkg@*", "bhl.proj"));
      proj.Setup();

      Assert.Single(proj.bindings);
      Assert.Equal("wild", proj.bindings[0].name);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void NestedIncludeWildcardWarningBubblesUpToRoot()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""includes"": [""" + Path.Combine(dir, "nope@*", "bhl.proj").Replace("\\", "\\\\") + @"""] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Single(proj.warnings);
      Assert.Contains("nope@*", proj.warnings[0]);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithWildcardNoMatchesWarnsInsteadOfThrowing()
  {
    var dir = MakeTempDir();
    try
    {
      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "nope@*", "bhl.proj"));

      proj.Setup();

      Assert.Empty(proj.bindings);
      Assert.Empty(proj.src_dirs);
      Assert.Single(proj.warnings);
      Assert.Contains("nope@*", proj.warnings[0]);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithLiteralPathNoMatchThrows()
  {
    var dir = MakeTempDir();
    try
    {
      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "nope", "bhl.proj"));

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithMultipleMatchesThrows()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg@1.0.0", "bhl.proj"), @"{ ""bindings"": [{ ""name"": ""dup"" }] }");
      WriteFile(Path.Combine(dir, "pkg@2.0.0", "bhl.proj"), @"{ ""bindings"": [{ ""name"": ""dup"" }] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "pkg@*", "bhl.proj"));

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithNonEmptyDefinesThrows()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg", "bhl.proj"), @"{ ""defines"": [""FOO""] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "pkg", "bhl.proj"));

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithLegacyBindingsDllThrows()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg", "bhl.proj"), @"{ ""bindings_dll"": ""./bindings.dll"" }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "pkg", "bhl.proj"));

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludedLegacyBindingsSourcesJoinTheLegacyEntry()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"), @"{ ""bindings_sources"": [""./bind/*.cs""] }");

      var proj = MakeProj(dir);
      proj.bindings_sources.Add("./register.cs");
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Single(proj.bindings);
      Assert.True(proj.bindings[0].is_legacy);
      Assert.Equal(new List<string> {
          BuildUtils.NormalizeFilePath(Path.Combine(dir, "register.cs")),
          BuildUtils.NormalizeFilePath(Path.Combine(lib_dir, "bind", "*.cs"))
        }, proj.bindings[0].sources);
      Assert.Equal(proj.bindings[0].sources, proj.bindings_sources);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void NestedIncludedLegacyBindingsSourcesAreRelativeToTheirFile()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      var sub_dir = Path.Combine(lib_dir, "sub");
      WriteFile(Path.Combine(sub_dir, "bhl.proj"), @"{ ""bindings_sources"": [""./sub.cs""] }");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"), @"{ ""includes"": [""./sub/bhl.proj""], ""bindings_sources"": [""./lib.cs""] }");

      //NOTE: no legacy fields of its own - the entry is made of the included ones
      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      Assert.Single(proj.bindings);
      Assert.True(proj.bindings[0].is_legacy);
      Assert.Contains(BuildUtils.NormalizeFilePath(Path.Combine(lib_dir, "lib.cs")), proj.bindings[0].sources);
      Assert.Contains(BuildUtils.NormalizeFilePath(Path.Combine(sub_dir, "sub.cs")), proj.bindings[0].sources);
      Assert.Equal(2, proj.bindings[0].sources.Count);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludeWithPostprocFieldsThrows()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg", "bhl.proj"), @"{ ""postproc_dll"": ""./postproc.dll"" }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "pkg", "bhl.proj"));

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludedScalarFieldsAreIgnored()
  {
    var dir = MakeTempDir();
    try
    {
      WriteFile(Path.Combine(dir, "pkg", "bhl.proj"),
        @"{ ""result_file"": ""./should_be_ignored.bytes"", ""tmp_dir"": ""./should_be_ignored"", ""verbosity"": 99 }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(dir, "pkg", "bhl.proj"));
      var expected_tmp_dir = proj.tmp_dir;
      proj.Setup();

      Assert.Empty(proj.result_file);
      Assert.Equal(BuildUtils.NormalizeFilePath(expected_tmp_dir), proj.tmp_dir);
      Assert.Equal(1, proj.verbosity);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void NestedIncludeCycleThrows()
  {
    var dir = MakeTempDir();
    try
    {
      var a_path = Path.Combine(dir, "a", "bhl.proj");
      var b_path = Path.Combine(dir, "b", "bhl.proj");
      WriteFile(a_path, $@"{{ ""includes"": [{JsonQuote(b_path)}] }}");
      WriteFile(b_path, $@"{{ ""includes"": [{JsonQuote(a_path)}] }}");

      var proj = MakeProj(dir);
      proj.includes.Add(a_path);

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void NestedIncludeExpandsTransitively()
  {
    var dir = MakeTempDir();
    try
    {
      var inner_path = Path.Combine(dir, "inner", "bhl.proj");
      var outer_path = Path.Combine(dir, "outer", "bhl.proj");
      WriteFile(inner_path, @"{ ""bindings"": [{ ""name"": ""inner_binding"" }] }");
      WriteFile(outer_path, $@"{{ ""includes"": [{JsonQuote(inner_path)}] }}");

      var proj = MakeProj(dir);
      proj.includes.Add(outer_path);
      proj.Setup();

      Assert.Single(proj.bindings);
      Assert.Equal("inner_binding", proj.bindings[0].name);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void DiamondSharedIncludeIsFoldedInOnlyOnce()
  {
    var dir = MakeTempDir();
    try
    {
      //NOTE: 'root' includes both 'a' and 'b', which each include the same shared 'common' -
      //      common's binding must end up in root exactly once, not duplicated per path
      var common_path = Path.Combine(dir, "common", "bhl.proj");
      var a_path = Path.Combine(dir, "a", "bhl.proj");
      var b_path = Path.Combine(dir, "b", "bhl.proj");
      WriteFile(common_path, @"{ ""bindings"": [{ ""name"": ""common_binding"" }] }");
      WriteFile(a_path, $@"{{ ""includes"": [{JsonQuote(common_path)}], ""bindings"": [{{ ""name"": ""a_binding"" }}] }}");
      WriteFile(b_path, $@"{{ ""includes"": [{JsonQuote(common_path)}], ""bindings"": [{{ ""name"": ""b_binding"" }}] }}");

      var proj = MakeProj(dir);
      proj.includes.Add(a_path);
      proj.includes.Add(b_path);
      proj.Setup();

      Assert.Equal(3, proj.bindings.Count);
      Assert.Single(proj.bindings, x => x.name == "common_binding");
      Assert.Single(proj.bindings, x => x.name == "a_binding");
      Assert.Single(proj.bindings, x => x.name == "b_binding");
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void SameNameFromTwoDifferentIncludesThrows()
  {
    var dir = MakeTempDir();
    try
    {
      var a_path = Path.Combine(dir, "a", "bhl.proj");
      var b_path = Path.Combine(dir, "b", "bhl.proj");
      WriteFile(a_path, @"{ ""bindings"": [{ ""name"": ""dup"" }] }");
      WriteFile(b_path, @"{ ""bindings"": [{ ""name"": ""dup"" }] }");

      var proj = MakeProj(dir);
      proj.includes.Add(a_path);
      proj.includes.Add(b_path);

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void SameNameBetweenRootAndIncludeThrows()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_path = Path.Combine(dir, "pkg", "bhl.proj");
      WriteFile(lib_path, @"{ ""bindings"": [{ ""name"": ""dup"" }] }");

      var proj = MakeProj(dir);
      proj.includes.Add(lib_path);
      proj.bindings.Add(new BindingsEntryConf { name = "dup" });

      Assert.Throws<Exception>(() => proj.Setup());
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  [Fact]
  public void IncludedBindingLoadsCorrectlyEndToEnd()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "pkg");
      WriteScriptedBinding(Path.Combine(lib_dir, "reg.bhl"), "included_e2e", "1.0.0");
      WriteFile(Path.Combine(lib_dir, "bhl.proj"),
        @"{ ""bindings"": [{ ""name"": ""included_e2e"", ""sources"": [""./reg.bhl""] }] }");

      var proj = MakeProj(dir);
      proj.includes.Add(Path.Combine(lib_dir, "bhl.proj"));
      proj.Setup();

      var bindings = (UserBindingsWithInfo)proj.LoadBindings();

      Assert.Single(bindings.info);
      Assert.Equal("included_e2e", bindings.info[0].name);
      Assert.Equal("1.0.0", bindings.info[0].version);
    }
    finally
    {
      Directory.Delete(dir, true);
    }
  }

  static string JsonQuote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

  // a library registers before whatever depends on it: the entry order is what the compiler
  // registers in, and the bytecode's native indices follow it
  [Fact]
  public void IncludedBindingsComeBeforeTheRootsOwn()
  {
    var dir = MakeTempDir();
    try
    {
      var lib_dir = Path.Combine(dir, "lib");
      Directory.CreateDirectory(lib_dir);
      File.WriteAllText(Path.Combine(lib_dir, "bhl.proj"), @"{
        ""name"": ""lib"",
        ""src_dirs"": [""./""],
        ""bindings"": [ { ""name"": ""lib_b"", ""sources"": [""./lib_bind.cs""] } ]
      }");
      File.WriteAllText(Path.Combine(lib_dir, "lib_bind.cs"), "//nothing to read here");

      File.WriteAllText(Path.Combine(dir, "bhl.proj"), @"{
        ""includes"": [""./lib/bhl.proj""],
        ""src_dirs"": [""./""],
        ""bindings"": [ { ""name"": ""root_b"", ""sources"": [""./root_bind.cs""] } ]
      }");
      File.WriteAllText(Path.Combine(dir, "root_bind.cs"), "//nothing to read here");

      var proj = ProjectConf.ReadFromFile(Path.Combine(dir, "bhl.proj"));

      var names = proj.bindings.Where(b => !b.is_legacy).Select(b => b.name).ToList();
      Assert.Equal(new List<string>() { "lib_b", "root_b" }, names);
    }
    finally { Directory.Delete(dir, true); }
  }
}
