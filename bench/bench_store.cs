using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What a store costs: a non scalar local (SetVar), a captured local (SetRef), a global (SetGVar),
//a field (SetVarAttr), an array item (ArrIdxW), a map entry (MapIdxW), and a map read (MapIdx)
//by an int and by a string key
public class BenchStore : BHL_TestBase
{
  const int N = 1000;

  VM vm;
  Dictionary<string, FuncSymbolScript> funcs = new Dictionary<string, FuncSymbolScript>();

  public BenchStore()
  {
    string test = @"
    class P {
      int x
    }

    P gq = {}

    func int empty_loop(int n)
    {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = i
      }
      return s + 1
    }

    func int set_var(int n)
    {
      P p = {x: 1}
      P q = {}
      for(int i = 0; i < n; i++) {
        q = p
      }
      return q.x * n
    }

    func int set_ref(int n)
    {
      P p = {x: 1}
      P q = {}
      func() fn = func() { q = p }
      for(int i = 0; i < n; i++) {
        q = p
      }
      return q.x * n
    }

    func int set_gvar(int n)
    {
      P p = {x: 1}
      for(int i = 0; i < n; i++) {
        gq = p
      }
      return gq.x * n
    }

    func int set_attr(int n)
    {
      P p = {}
      for(int i = 0; i < n; i++) {
        p.x = i
      }
      return p.x + 1
    }

    func int arr_set(int n)
    {
      []int arr = [0]
      for(int i = 0; i < n; i++) {
        arr[0] = i
      }
      return arr[0] + 1
    }

    func int map_set(int n)
    {
      [int]int m = [[1, 0]]
      for(int i = 0; i < n; i++) {
        m[1] = i
      }
      return m[1] + 1
    }

    func int map_get(int n)
    {
      [int]int m = [[1, 1]]
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + m[1]
      }
      return s
    }

    func int map_get_str(int n)
    {
      [string]int m = [[""key"", 1]]
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + m[""key""]
      }
      return s
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    foreach(var name in new[] {"empty_loop", "set_var", "set_ref", "set_gvar", "set_attr", "arr_set", "map_set", "map_get", "map_get_str"})
    {
      vm.TryFindFuncAddr(name, out var addr);
      funcs[name] = addr.fs;
      var res = (int)vm.Execute(addr.fs, N).Pop().num;
      if(res != N)
        throw new Exception(name + " returned " + res);
    }
  }

  //the loop storing a scalar local instead
  [Benchmark(Baseline = true)]
  public void EmptyLoop() => vm.Execute(funcs["empty_loop"], N);

  [Benchmark]
  public void SetVar() => vm.Execute(funcs["set_var"], N);

  [Benchmark]
  public void SetRef() => vm.Execute(funcs["set_ref"], N);

  [Benchmark]
  public void SetGVar() => vm.Execute(funcs["set_gvar"], N);

  [Benchmark]
  public void SetAttr() => vm.Execute(funcs["set_attr"], N);

  [Benchmark]
  public void ArrSet() => vm.Execute(funcs["arr_set"], N);

  [Benchmark]
  public void MapSet() => vm.Execute(funcs["map_set"], N);

  [Benchmark]
  public void MapGet() => vm.Execute(funcs["map_get"], N);

  [Benchmark]
  public void MapGetStr() => vm.Execute(funcs["map_get_str"], N);
}
