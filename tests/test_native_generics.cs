using System;
using System.Collections.Generic;
using bhl;
using Xunit;

public class TestNativeGenerics : BHL_TestBase
{
  const string Script = @"
    import "":std""

    func string show<T>([]T arr) {
      string s = """"
      foreach(T it in arr) {
        s += (string)(any)it + "" ""
      }
      return s
    }

    func []T sorted<T : comparable>([]T arr) {
      std.Sort(arr)
      return arr
    }
    ";

  [Theory]
  [InlineData("[]int a = [3, -1, 2, 10, 2]\n std.Sort(a)\n return show(a)", "-1 2 2 3 10 ")]
  [InlineData("[]float a = [3, 1.5, 2]\n std.Sort(a)\n return show(a)", "1.5 2 3 ")]
  [InlineData("[]int a = []\n std.Sort(a)\n return show(a)", "")]
  [InlineData("[]int a = [2, 1]\n std.Sort<int>(a)\n return show(a)", "1 2 ")]
  [InlineData("return show(sorted([2, 3, 1]))", "1 2 3 ")]
  [InlineData("any a = sorted([2, 1])\n return a is []int ? \"y\" : \"n\"", "y")]
  public void TestSort(string code, string result)
  {
    var vm = MakeVM(Script + "func string test() {\n" + code + "\n}");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("[]string a = [\"b\"]\n std.Sort(a)", "type 'string' doesn't satisfy 'T : comparable' of 'Sort'")]
  [InlineData("std.Sort(1)", "incompatible types")]
  [InlineData("std.Sort([])", "can't determine type of [..] expression")]
  [InlineData("std.Sort<int, int>([1])", "'Sort' has 1 type parameter(s), got 2")]
  [InlineData("var f = std.Sort", "generic function 'Sort' can only be called")]
  public void TestSortErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(Script + "func test() {\n" + code + "\n}"), error);
  }

  [Fact]
  public void TestSortOfNativeList()
  {
    var list = new List<int> { 3, 1, 2 };
    var ts_fn = new Action<Types>(ts =>
    {
      var type = new NativeListTypeSymbol<int>(new Origin(), "List_int", v => (int)v.num, (_, n) => n, Types.Int);
      type.Setup();
      ts.ns.Define(type);
      ts.ns.Define(new FuncSymbolNative(new Origin(), "get", ts.T("List_int"), (exec, _) =>
      {
        exec.stack.Push(Val.NewObj(list, type));
        return null;
      }));
    });
    var vm = MakeVM("import \":std\"\nfunc test() { std.Sort(get()) }", ts_fn);
    Execute(vm, "test");
    Assert.Equal(new[] { 1, 2, 3 }, list);
    CommonChecks(vm);
  }

  //the types a native function gets
  [Fact]
  public void TestTypeArguments()
  {
    var ts_fn = new Action<Types>(ts =>
    {
      var K = new TypeParamType("K", 0);
      var V = new TypeParamType("V", 1);
      ts.ns.Define(new FuncSymbolNative(new Origin(), "names", new[] { K, V }, Types.String, (exec, _) =>
      {
        exec.stack.Pop()._refc?.Release();
        var types = (TupleType)exec.stack.Pop().obj;
        exec.stack.Push(types[0].Get().GetName() + "," + types[1].Get().GetName());
        return null;
      }, new FuncArgSymbol("k", new ProxyType(K))));
    });
    var vm = MakeVM(@"
    func string pass<A, B>(A a, B b) { return names<B, []A>(b) }
    func string test() { return names<int, string>(1) + ""|"" + pass(1, ""s"") }", ts_fn);
    Assert.Equal("int,string|string,[]int", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }
}
