using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What a captured scalar local costs to read and to write, against a plain local,
//outside of the lambda that captured it and inside of it
public class BenchCapturedVar : BHL_TestBase
{
  const int N = 1000;

  VM vm;
  Dictionary<string, FuncSymbolScript> funcs = new Dictionary<string, FuncSymbolScript>();

  public BenchCapturedVar()
  {
    string test = @"
    func int plain_read(int n)
    {
      int a = 1
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + a
      }
      return s
    }

    func int captured_read(int n)
    {
      int a = 1
      func() fn = func() { a = 1 }
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + a
      }
      return s
    }

    func int plain_write(int n)
    {
      int a = 0
      for(int i = 0; i < n; i++) {
        a = i
      }
      return a + 1
    }

    func int captured_write(int n)
    {
      int a = 0
      func() fn = func() { a = 1 }
      for(int i = 0; i < n; i++) {
        a = i
      }
      return a + 1
    }

    func int in_lambda(int n)
    {
      int s = 0
      func() fn = func() {
        for(int i = 0; i < n; i++) {
          s = s + 1
        }
      }
      fn()
      return s
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    foreach(var name in new[] {"plain_read", "captured_read", "plain_write", "captured_write", "in_lambda"})
    {
      vm.TryFindFuncAddr(name, out var addr);
      funcs[name] = addr.fs;
      var res = (int)vm.Execute(addr.fs, N).Pop().num;
      if(res != N)
        throw new Exception(name + " returned " + res);
    }
  }

  [Benchmark(Baseline = true)]
  public void PlainRead() => vm.Execute(funcs["plain_read"], N);

  [Benchmark]
  public void CapturedRead() => vm.Execute(funcs["captured_read"], N);

  [Benchmark]
  public void PlainWrite() => vm.Execute(funcs["plain_write"], N);

  [Benchmark]
  public void CapturedWrite() => vm.Execute(funcs["captured_write"], N);

  //the loop bound and the sum are both captured: two reads and a write an iteration
  [Benchmark]
  public void InLambda() => vm.Execute(funcs["in_lambda"], N);
}
