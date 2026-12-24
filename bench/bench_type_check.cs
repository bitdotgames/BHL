using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What an 'is' and an 'as' cost: against the very class, a base class, an implemented interface,
//and an interface the class has nothing to do with
public class BenchTypeCheck : BHL_TestBase
{
  const int N = 1000;

  VM vm;
  Dictionary<string, FuncSymbolScript> funcs = new Dictionary<string, FuncSymbolScript>();
  Dictionary<string, int> expected = new Dictionary<string, int>() {
    {"empty_loop", N}, {"is_exact", N}, {"is_base", N}, {"is_iface", N}, {"is_miss", 0}, {"as_base", N}
  };

  public BenchTypeCheck()
  {
    string test = @"
    interface IFoo {
      func int foo()
    }

    interface IBar {
      func int bar()
    }

    class Base {
      int x
    }

    class Mid : Base {
    }

    class Sub : Mid, IFoo {
      func int foo() { return 1 }
    }

    func int empty_loop(int n)
    {
      bool t = true
      int c = 0
      for(int i = 0; i < n; i++) {
        if(t) {
          c = c + 1
        }
      }
      return c
    }

    func int is_exact(int n)
    {
      Sub s = {}
      int c = 0
      for(int i = 0; i < n; i++) {
        if(s is Sub) {
          c = c + 1
        }
      }
      return c
    }

    func int is_base(int n)
    {
      Sub s = {}
      int c = 0
      for(int i = 0; i < n; i++) {
        if(s is Base) {
          c = c + 1
        }
      }
      return c
    }

    func int is_iface(int n)
    {
      Sub s = {}
      int c = 0
      for(int i = 0; i < n; i++) {
        if(s is IFoo) {
          c = c + 1
        }
      }
      return c
    }

    func int is_miss(int n)
    {
      Sub s = {}
      int c = 0
      for(int i = 0; i < n; i++) {
        if(s is IBar) {
          c = c + 1
        }
      }
      return c
    }

    func int as_base(int n)
    {
      Sub s = {}
      int c = 0
      for(int i = 0; i < n; i++) {
        Base b = s as Base
        if(b != null) {
          c = c + 1
        }
      }
      return c
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    foreach(var kv in expected)
    {
      vm.TryFindFuncAddr(kv.Key, out var addr);
      funcs[kv.Key] = addr.fs;
      var res = (int)vm.Execute(addr.fs, N).Pop().num;
      if(res != kv.Value)
        throw new Exception(kv.Key + " returned " + res);
    }
  }

  [Benchmark(Baseline = true)]
  public void EmptyLoop() => vm.Execute(funcs["empty_loop"], N);

  [Benchmark]
  public void IsExact() => vm.Execute(funcs["is_exact"], N);

  [Benchmark]
  public void IsBase() => vm.Execute(funcs["is_base"], N);

  [Benchmark]
  public void IsIface() => vm.Execute(funcs["is_iface"], N);

  [Benchmark]
  public void IsMiss() => vm.Execute(funcs["is_miss"], N);

  [Benchmark]
  public void AsBase() => vm.Execute(funcs["as_base"], N);
}
