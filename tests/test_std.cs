using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class TestStd : BHL_TestBase
{
  [Fact]
  public void TestSimpleIO()
  {
    string bhl = @"
    import "":std:io""  
    func test() {
      std.io.WriteLine(""Hello!"")
    }
    ";

    var vm = MakeVM(bhl);
    var w = new StringWriter();
    var std_out = Console.Out;
    Console.SetOut(w);

    Execute(vm, "test");
    Console.SetOut(std_out);

    AssertEqual("Hello!", w.ToString().Trim('\r', '\n'));
    CommonChecks(vm);
  }

  // A name starting with ':' is a native module and nothing else: a script file named like a native module is
  // imported by its own name and isn't shadowed
  [Fact]
  public async Task TestNativeModuleDoesNotShadowFile()
  {
    string file_std = @"
      func int foo() { return 42 }
    ";

    string file_test = @"
    import ""std""
    import "":std""

    func int test() {
      std.GetType(""int"")
      return foo()
    }
    ";

    var vm = await MakeVM(new Dictionary<string, string>()
      {
        {"std.bhl", file_std},
        {"test.bhl", file_test},
      }
    );
    vm.LoadModule("test");
    Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestNativeModuleImportedWithoutColonIsAnErrorWithAHint()
  {
    string file_test = @"
    import ""std/io""

    func test() {}
    ";

    await AssertErrorAsync<Exception>(async delegate()
      {
        await CompileFiles(new Dictionary<string, string>()
          {
            {"test.bhl", file_test},
          }
        );
      },
      "invalid import 'std/io': a native module is imported as ':std:io'",
      new PlaceAssert(file_test, @"
    import ""std/io""
----^"
      )
    );
  }

  [Fact]
  public async Task TestNativeModuleNameIsNeverAFile()
  {
    string file_test = @"
    import "":a""

    func test() {}
    ";

    await AssertErrorAsync<Exception>(async delegate()
      {
        await CompileFiles(new Dictionary<string, string>()
          {
            {"a.bhl", "func foo() {}"},
            {"test.bhl", file_test},
          }
        );
      },
      "invalid import ':a'",
      new PlaceAssert(file_test, @"
    import "":a""
----^"
      )
    );
  }

  [Fact]
  public void TestNativeModuleWithoutColonIsNotRegistered()
  {
    var ts = new Types();
    var ex = Assert.Throws<Exception>(() => ts.RegisterModule(new ModuleDeclared("mine")));
    Assert.Contains("must start with ':'", ex.Message);
    ts.RegisterModule(new ModuleDeclared(":mine"));
    Assert.NotNull(ts.FindRegisteredModule(":mine"));
  }
}
