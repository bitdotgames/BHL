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

  const string Units = @"
    class Unit { string name
     int hp }

    func []Unit units() {
      return [{name: ""a"", hp: 3}, {name: ""b"", hp: 1}, {name: ""c"", hp: 3}, {name: ""d"", hp: 1}, {name: ""e"", hp: 2}]
    }

    func string names([]Unit us) {
      string s = """"
      foreach(Unit u in us) {
        s += u.name
      }
      return s
    }

    func int hp(Unit u) { return u.hp }
    func int zero(Unit u) { return 0 }
    func bool fail(Unit u) { []int a = []
     return a[5] == 1 }
    func []T sorted_by<T, K : comparable>([]T arr, func K(T) key) {
      std.SortBy(arr, key)
      return arr
    }
    ";

  [Theory]
  [InlineData("var u = units()\n std.SortBy(u, func int(Unit u) { return u.hp })\n return names(u)", "bdeac")]
  [InlineData("var u = units()\n std.SortBy(u, func float(Unit u) { return -u.hp * 0.5 })\n return names(u)", "acebd")]
  [InlineData("var u = units()\n std.SortBy(u, hp)\n std.SortBy(u, zero)\n return names(u)", "bdeac")]
  [InlineData("return names(sorted_by(units(), hp))", "bdeac")]
  [InlineData("[]Unit u = []\n std.SortBy(u, hp)\n return names(u)", "")]
  //captures and nested calls
  [InlineData("var u = units()\n int calls = 0\n int sign = -1\n std.SortBy(u, func int(Unit u) { calls++\n return u.hp * sign })\n return names(u) + (string)calls", "acebd5")]
  [InlineData("var u = units()\n std.SortBy(u, func int(Unit u) { var other = units()\n std.SortBy(other, hp)\n return other[0].hp + u.hp })\n return names(u)", "bdeac")]
  [InlineData("[]string s = [\"ccc\", \"a\", \"bb\"]\n std.SortBy(s, func int(string s) { defer { s = \"\" }\n return s.Count })\n return s[0] + s[1] + s[2]", "abbccc")]
  [InlineData("[]int a = [1, 2, 3]\n std.SortBy(a, func int(int i) { return -i })\n return show(a)", "3 2 1 ")]
  public void TestSortBy(string code, string result)
  {
    var vm = MakeVM(Script + Units + "func string test() {\n" + code + "\n}");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("func int(Unit u) { return fail(u) ? 1 : 0 }", "Index was out of range")]
  [InlineData("func int(Unit u) { us.Add(u)\n return 0 }", "Array was changed while being sorted")]
  [InlineData("func int(Unit u) { us.Clear()\n return 0 }", "Array was changed while being sorted")]
  public void TestSortByKeyFails(string key, string error)
  {
    var vm = MakeVM(Script + Units + "[]Unit us = []\nfunc test() {\n us = units()\n std.SortBy(us, " + key + ")\n}\nfunc string left() { return names(us) }\nfunc reset() { us = [] }");
    var fb = vm.Start("test");
    AssertError<Exception>(() => vm.Tick(), error);
    fb.Stop();
    if(error.StartsWith("Index"))
      Assert.Equal("abcde", Execute(vm, "left").Stack.Pop().str);
    Execute(vm, "reset");
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("std.SortBy(units(), coro func int(Unit u) { yield()\n return 1 })", "incompatible types")]
  [InlineData("std.SortBy(units(), func string(Unit u) { return u.name })", "type 'string' doesn't satisfy 'K : comparable' of 'SortBy'")]
  [InlineData("std.SortBy(units(), func int(int u) { return u })", "incompatible types")]
  public void TestSortByErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(Script + Units + "func test() {\n" + code + "\n}"), error);
  }

  [Fact]
  public void TestSortByNativeKey()
  {
    var ts_fn = new Action<Types>(ts =>
      ts.ns.Define(new FuncSymbolNative(new Origin(), "neg", Types.Int, (exec, _) =>
      {
        exec.stack.Push(-exec.stack.Pop().num);
        return null;
      }, new FuncArgSymbol("n", Types.Int))));
    var vm = MakeVM(Script + @"func string test() { []int a = [2, 3, 1]
      std.SortBy(a, neg)
      return show(a) }", ts_fn);
    Assert.Equal("3 2 1 ", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("return names(std.Filter(units(), func bool(Unit u) { return u.hp > 1 }))", "ace")]
  [InlineData("return names(std.Filter(units(), func bool(Unit u) { return false }))", "")]
  [InlineData("[]Unit u = []\n return names(std.Filter(u, func bool(Unit u) { return true }))", "")]
  [InlineData("return names(std.AllMinBy(units(), hp))", "bd")]
  [InlineData("return names(std.AllMinBy(units(), func float(Unit u) { return -u.hp * 0.5 }))", "ac")]
  [InlineData("return names(std.AllMinBy(units(), zero))", "abcde")]
  [InlineData("[]Unit u = []\n return names(std.AllMinBy(u, hp))", "")]
  [InlineData("return names(std.AllMinBy(std.Filter(units(), func bool(Unit u) { return u.hp > 1 }), hp))", "e")]
  //the source stays as it was, the result is a new array
  [InlineData("var u = units()\n var r = std.Filter(u, func bool(Unit u) { return true })\n r.Clear()\n return names(u)", "abcde")]
  [InlineData("return show(std.Filter([3, 1, 2], func bool(int i) { return i != 1 }))", "3 2 ")]
  [InlineData("[]string s = std.AllMinBy([\"cc\", \"a\", \"b\"], func int(string s) { return s.Count })\n return s[0] + s[1]", "ab")]
  [InlineData("any a = keep([1])\n return a is []int ? \"y\" : \"n\"", "y")]
  //an item is the one 'pred' was called with
  [InlineData("var u = units()\n int i = 0\n return names(std.Filter(u, func bool(Unit it) { u[i] = {name: \"x\"}\n i++\n return true }))", "abcde")]
  public void TestFilterAndAllMinBy(string code, string result)
  {
    var vm = MakeVM(Script + Units + @"func []T keep<T>([]T arr) { return std.Filter(arr, func bool(T it) { return true }) }
      func string test() {" + "\n" + code + "\n}");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("std.Filter(us, fail)", "Index was out of range")]
  [InlineData("std.Filter(us, func bool(Unit u) { us.Clear()\n return true })", "Array was changed while being iterated")]
  [InlineData("std.AllMinBy(us, func int(Unit u) { us.Add(u)\n return 0 })", "Array was changed while being iterated")]
  public void TestFilterAndAllMinByFail(string call, string error)
  {
    var vm = MakeVM(Script + Units + "[]Unit us = []\nfunc test() {\n us = units()\n var r = " + call + "\n}\nfunc reset() { us = [] }");
    var fb = vm.Start("test");
    AssertError<Exception>(() => vm.Tick(), error);
    fb.Stop();
    Execute(vm, "reset");
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("var r = std.Filter(units(), hp)", "incompatible types")]
  [InlineData("var r = std.Filter(units(), coro func bool(Unit u) { yield()\n return true })", "incompatible types")]
  [InlineData("var r = std.AllMinBy(units(), func string(Unit u) { return u.name })", "type 'string' doesn't satisfy 'K : comparable' of 'AllMinBy'")]
  public void TestFilterAndAllMinByErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(Script + Units + "func test() {\n" + code + "\n}"), error);
  }

  //std.Sort has []T too, but its T is comparable
  [Fact]
  public void TestSameTypeParamNameInAnotherFunction()
  {
    var ts_fn = new Action<Types>(ts =>
    {
      var T = new TypeParamType("T", 0);
      var arr = ts.TArr(new ProxyType(T));
      ts.ns.Define(new FuncSymbolNative(new Origin(), "same", new[] { T }, arr, (exec, _) =>
      {
        var res = exec.stack.Pop();
        exec.stack.Pop();
        exec.stack.Push(res);
        return null;
      }, new FuncArgSymbol("arr", arr)));
    });
    var vm = MakeVM(Script + Units + "func string test() { return names(same(units())) }", ts_fn);
    Assert.Equal("abcde", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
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

  //the example of docs/csharp-bindings.md
  [Theory]
  [InlineData("return show(Where([1, 5, 9], func bool(int n) { return n > 3 }))", "5 9 ")]
  [InlineData("return names(Where(units(), func bool(Unit u) { return u.hp > 1 }))", "ace")]
  public void TestDocsExample(string code, string result)
  {
    var ts_fn = new Action<Types>(types =>
    {
      var T = new TypeParamType("T", 0);
      var arr_type = types.TArr(types.T(T));
      var fn = new FuncSymbolNative(new Origin(), "Where", new[] { T }, arr_type,
          delegate(VM.ExecState exec, FuncArgsInfo args_info)
          {
              // Peek: what a function called needs stays on the stack until it's done
              var pred     = (VM.FuncPtr)exec.stack.Peek().obj;
              var arr      = exec.stack.Peek(2);
              var type     = (ArrayTypeSymbol)arr.type;
              // []T with the actual T, e.g. []int; the types are the first argument
              var res_type = (ArrayTypeSymbol)Generics.ResolveOwnType(exec.stack.Peek(3), arr_type.Get());

              Val res = default;
              res_type.ArrCreate(exec.vm, ref res);
              exec.stack.Push(res);

              for(int i = 0; i < type.ArrCount(arr); ++i)
              {
                  var item = type.ArrGetAt(arr, i);
                  exec.stack.Push(item);
                  exec.stack.Push(item.Clone());
                  exec.Call(pred, 1); // takes 1 argument, leaves the result
                  if(exec.stack.Pop().bval)
                      res_type.ArrAdd(res, item);
                  exec.stack.Pop()._refc?.Release(); // item
              }

              exec.stack.Pop(); // res
              exec.stack.Pop()._refc?.Release(); // pred
              exec.stack.Pop()._refc?.Release(); // arr
              exec.stack.Pop(); // the types
              exec.stack.Push(res);
              return null;
          },
          new FuncArgSymbol("arr", arr_type),
          new FuncArgSymbol("pred", types.TFunc(Types.Bool, types.T(T)))
      );
      types.ns.Define(fn);
    });
    var vm = MakeVM(Script + Units + "func string test() {\n" + code + "\n}", ts_fn);
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("f(1.5)", "float7")]
  [InlineData("f(\"s\", 3)", "string3")]
  [InlineData("f<any>(1)", "any7")]
  [InlineData("C.f(true, 3)", "bool3")]
  [InlineData("C.f<any>(true)", "any7")]
  public void TestDefaultArgsAndStaticMethod(string call, string result)
  {
    var ts_fn = new Action<Types>(ts =>
    {
      FuncSymbolNative Make(FuncAttrib attribs)
      {
        var T = new TypeParamType("T", 0);
        return new FuncSymbolNative(new Origin(), "f", new[] { T }, attribs, Types.String, 1, (exec, info) =>
        {
          int n = info.IsDefaultArgUsed(0) ? 7 : (int)exec.stack.Pop().num;
          exec.stack.Pop()._refc?.Release();
          var types = (TupleType)exec.stack.Pop().obj;
          exec.stack.Push(types[0].Get().GetName() + n);
          return null;
        }, new FuncArgSymbol("v", ts.T(T)), new FuncArgSymbol("n", Types.Int));
      }

      ts.ns.Define(Make(FuncAttrib.None));
      var cl = new ClassSymbolNative(new Origin(), "C", (VM.ExecState _, ref Val v, IType type) => v.SetObj(new object(), type));
      ts.ns.Define(cl);
      cl.Define(Make(FuncAttrib.Static));
      cl.Setup();
    });
    var vm = MakeVM("func string test() { return " + call + " }", ts_fn);
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestCoro()
  {
    var ts_fn = new Action<Types>(ts =>
    {
      var T = new TypeParamType("T", 0);
      ts.ns.Define(new FuncSymbolNative(new Origin(), "later", new[] { T }, FuncAttrib.Coro, ts.T(T), 0,
        (exec, _) => CoroutinePool.New<Later>(exec.vm), new FuncArgSymbol("v", ts.T(T))));
    });
    var vm = MakeVM("coro func int test() { return yield later(5) }", ts_fn);
    var fb = vm.Start("test");
    Assert.True(vm.Tick());
    Assert.False(vm.Tick());
    Assert.Equal(5, fb.Stack.Pop().num);
    CommonChecks(vm);
  }

  class Later : Coroutine
  {
    bool waited;

    public override void Tick(VM.ExecState exec)
    {
      if(!waited)
      {
        waited = true;
        exec.status = BHS.RUNNING;
        return;
      }
      var v = exec.stack.Pop();
      exec.stack.Pop();
      exec.stack.Push(v);
    }

    public override void Destruct(VM.ExecState exec)
    {
      waited = false;
    }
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
