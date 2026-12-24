using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What a new instance of a script class costs: two fields, eight fields,
//and two fields with eight methods (a method takes a slot of an instance too)
public class BenchNew : BHL_TestBase
{
  const int N = 1000;

  VM vm;
  Dictionary<string, FuncSymbolScript> funcs = new Dictionary<string, FuncSymbolScript>();

  public BenchNew()
  {
    string test = @"
    class F2 {
      int a
      string b
    }

    class F8 {
      int f0
      int f1
      int f2
      int f3
      int f4
      int f5
      int f6
      int f7
    }

    class F2M8 {
      int a
      string b
      func int m0() { return 0 }
      func int m1() { return 1 }
      func int m2() { return 2 }
      func int m3() { return 3 }
      func int m4() { return 4 }
      func int m5() { return 5 }
      func int m6() { return 6 }
      func int m7() { return 7 }
    }

    func int empty_loop(int n)
    {
      int c = 0
      for(int i = 0; i < n; i++) {
        c = c + 1
      }
      return c
    }

    func int new_f2(int n)
    {
      int c = 0
      for(int i = 0; i < n; i++) {
        F2 o = {}
        c = c + 1
      }
      return c
    }

    func int new_f8(int n)
    {
      int c = 0
      for(int i = 0; i < n; i++) {
        F8 o = {}
        c = c + 1
      }
      return c
    }

    func int new_f2m8(int n)
    {
      int c = 0
      for(int i = 0; i < n; i++) {
        F2M8 o = {}
        c = c + 1
      }
      return c
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    foreach(var name in new[] {"empty_loop", "new_f2", "new_f8", "new_f2m8"})
    {
      vm.TryFindFuncAddr(name, out var addr);
      funcs[name] = addr.fs;
      var res = (int)vm.Execute(addr.fs, N).Pop().num;
      if(res != N)
        throw new Exception(name + " returned " + res);
    }
  }

  [Benchmark(Baseline = true)]
  public void EmptyLoop() => vm.Execute(funcs["empty_loop"], N);

  [Benchmark]
  public void NewF2() => vm.Execute(funcs["new_f2"], N);

  [Benchmark]
  public void NewF8() => vm.Execute(funcs["new_f8"], N);

  [Benchmark]
  public void NewF2M8() => vm.Execute(funcs["new_f2m8"], N);
}
