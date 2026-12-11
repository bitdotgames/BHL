using System;
using bhl;
using Xunit;

public class TestLeaks : BHL_TestBase
{
  [Fact]
  public void TestCycleThroughMethodPtrIsReported()
  {
    string bhl = @"
    class Button {
      func() on_click
    }

    class Panel {
      Button btn

      func Panel() {
        this.btn = new Button
        this.btn.on_click = this.OnClick
      }

      func OnClick() { }
    }

    func test() {
      var p = new Panel
    }
    ";

    var vm = MakeVM(bhl);
    Execute(vm, "test");

    string leaks = vm.DumpLeaks();
    AssertContains(leaks, "Leaked objects: 3");
    AssertContains(leaks, "Panel (refs 1) held by: func ptr");
    AssertContains(leaks, "Button (refs 1) held by: Panel.btn");
    AssertContains(leaks, "held by: Button.on_click");
    AssertContains(leaks, "Cycle: Panel.btn -> Button.on_click -> func ptr");
    AssertContains(leaks, " (captured) -> Panel\n");
  }

  [Fact]
  public void TestObjectHeldFromOutsideAndArrayCycle()
  {
    string bhl = @"
    class Node {
      []Node links
    }

    Node kept

    func test() {
      Node a = {links: []}
      Node b = {links: []}
      a.links.Add(b)
      b.links.Add(a)
      kept = {}
    }
    ";

    var vm = MakeVM(bhl);
    Execute(vm, "test");

    string leaks = vm.DumpLeaks();
    AssertContains(leaks, "held by: something else (a global, a fiber or native code)");
    AssertContains(leaks, "Cycle: Node.links -> []Node[0] -> Node.links -> []Node[0] -> Node\n");

    //the global is released with its module, the cycle stays
    vm.UnloadModules();
    leaks = vm.DumpLeaks();
    AssertContains(leaks, "Leaked objects: 4");
    Assert.DoesNotContain("something else", leaks);
  }

  [Fact]
  public void TestNothingIsReportedWithoutLeaksOrTracking()
  {
    string bhl = @"
    class Foo {
      func() cb
      func Foo() { this.cb = this.Bar }
      func Bar() { }
    }

    func clean() {
      []int a = [1, 2]
    }

    func leak() {
      var f = new Foo
    }
    ";

    var vm = MakeVM(bhl);
    Execute(vm, "clean");
    Assert.Equal("", vm.DumpLeaks());

    var ts = new Types();
    var untracked = new VM(ts);
    untracked.LoadModule(new Module(Compile(bhl)));
    Execute(untracked, "leak");
    Assert.Equal("", untracked.DumpLeaks());
  }
}
