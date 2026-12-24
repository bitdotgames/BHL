using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What a read of a script class field costs, by where the instance sits:
//a local (GetVarAttr), a captured local (GetRefAttr), a global (GetGVarAttr), the stack top (GetAttr)
public class BenchFieldRead : BHL_TestBase
{
  const int READS = 1000;

  VM vm;
  Dictionary<string, FuncSymbolScript> funcs = new Dictionary<string, FuncSymbolScript>();

  public BenchFieldRead()
  {
    string test = @"
    class P {
      int x
    }

    class Holder {
      P p
    }

    P gp = {}

    func int empty_loop(int n)
    {
      int one = 1
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + one
      }
      return s
    }

    func int local(int n)
    {
      P p = {x: 1}
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + p.x
      }
      return s
    }

    func int captured(int n)
    {
      P p = {x: 1}
      func() fn = func() { p.x = 1 }
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + p.x
      }
      return s
    }

    func int global(int n)
    {
      gp.x = 1
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + gp.x
      }
      return s
    }

    func int nested(int n)
    {
      Holder h = {p: {x: 1}}
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + h.p.x
      }
      return s
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    foreach(var name in new[] {"empty_loop", "local", "captured", "global", "nested"})
    {
      vm.TryFindFuncAddr(name, out var addr);
      funcs[name] = addr.fs;
      var res = (int)vm.Execute(addr.fs, READS).Pop().num;
      if(res != READS)
        throw new Exception(name + " returned " + res);
    }
  }

  //the loop reading a local int instead: the difference over READS is one field read
  [Benchmark(Baseline = true)]
  public void EmptyLoop() => vm.Execute(funcs["empty_loop"], READS);

  [Benchmark]
  public void Local() => vm.Execute(funcs["local"], READS);

  [Benchmark]
  public void Captured() => vm.Execute(funcs["captured"], READS);

  [Benchmark]
  public void Global() => vm.Execute(funcs["global"], READS);

  //h.p.x: the second read is off the stack top
  [Benchmark]
  public void Nested() => vm.Execute(funcs["nested"], READS);
}
