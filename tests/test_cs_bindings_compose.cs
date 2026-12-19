using System;
using System.Collections.Generic;
using System.IO;
using bhl;
using Xunit;

// The sources of a project have one entry class
public class TestCsBindingsCompose : BHL_TestBase
{
  static string MakeTempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "bhl_cs_compose_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  static string WriteApp(string dir, string body)
  {
    var path = Path.Combine(dir, "app.cs");
    File.WriteAllText(path, @"
using bhl;
namespace app
{
public class AppBindings : IUserBindings
{
  public void Register(Types types)
  {
" + body + @"
  }
}
}
");
    return path;
  }

  static Types Read(params string[] files)
  {
    var ts = new Types();
    new CsSourceBindings(new List<string>(files)).Register(ts);
    return ts;
  }

  [Fact]
  public void TestTwoRegisterClassesInOneEntryIsRejected()
  {
    var dir = MakeTempDir();
    try
    {
      var lib = Path.Combine(dir, "lib.cs");
      File.WriteAllText(lib, @"
using bhl;
namespace lib
{
public class LibBindings : IUserBindings { public void Register(Types types) {} }
}
");
      var app = WriteApp(dir, "");

      var e = Assert.Throws<CsBindingsException>(() => Read(lib, app));
      Assert.Contains("more than one", e.Message);
    }
    finally { Directory.Delete(dir, true); }
  }
}
