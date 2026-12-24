using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using bhl;

//What a call through a func ptr costs, by where the ptr sits on the stack:
//a var (fn(1)) or a class field (h.cb(1)), script or native callee.
//DirectCall is here to catch a change that taxes every frame exit
public class BenchFuncPtrCall : BHL_TestBase
{
  const int CALLS = 1000;

  VM vm;
  Dictionary<string, FuncSymbolScript> funcs = new Dictionary<string, FuncSymbolScript>();

  public BenchFuncPtrCall()
  {
    string test = @"
    func int one(int x)
    {
      return 1
    }

    func int one3(int a, int b, int c)
    {
      return 1
    }

    class Holder {
      func int(int) cb
      func int(int,int,int) cb3
    }

    func int empty_loop(int n)
    {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + 1
      }
      return s
    }

    func int direct_call(int n)
    {
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + one(1)
      }
      return s
    }

    func int ptr_var(int n)
    {
      func int(int) fn = one
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + fn(1)
      }
      return s
    }

    func int ptr_field(int n)
    {
      Holder h = {}
      h.cb = one
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + h.cb(1)
      }
      return s
    }

    func int ptr_field3(int n)
    {
      Holder h = {}
      h.cb3 = one3
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + h.cb3(1, 2, 3)
      }
      return s
    }

    func int native_ptr_var(int n)
    {
      func int(int) fn = nat_one
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + fn(1)
      }
      return s
    }

    func int native_ptr_field(int n)
    {
      Holder h = {}
      h.cb = nat_one
      int s = 0
      for(int i = 0; i < n; i++) {
        s = s + h.cb(1)
      }
      return s
    }
    ";

    vm = MakeVM(new Dictionary<string, string>() {
        {"test.bhl", test},
      }, ts => ts.ns.Define(new FuncSymbolNative(new Origin(), "nat_one", ts.T("int"),
        (VM.ExecState exec, FuncArgsInfo args_info) =>
        {
          exec.stack.PopRelease();
          exec.stack.Push(Val.NewInt(1));
          return null;
        },
        new FuncArgSymbol("x", ts.T("int"))
      ))
    ).GetAwaiter().GetResult();

    vm.LoadModule("test");
    foreach(var name in new[] {"empty_loop", "direct_call", "ptr_var", "ptr_field", "ptr_field3", "native_ptr_var", "native_ptr_field"})
    {
      vm.TryFindFuncAddr(name, out var addr);
      funcs[name] = addr.fs;
      var res = (int)vm.Execute(addr.fs, CALLS).Pop().num;
      if(res != CALLS)
        throw new Exception(name + " returned " + res);
    }
  }

  //the loop without a call: the difference over CALLS is one call
  [Benchmark(Baseline = true)]
  public void EmptyLoop() => vm.Execute(funcs["empty_loop"], CALLS);

  [Benchmark]
  public void DirectCall() => vm.Execute(funcs["direct_call"], CALLS);

  //fn(1): ptr above the arg
  [Benchmark]
  public void PtrVar() => vm.Execute(funcs["ptr_var"], CALLS);

  //h.cb(1): ptr under the arg
  [Benchmark]
  public void PtrField() => vm.Execute(funcs["ptr_field"], CALLS);

  //h.cb3(1, 2, 3): ptr under three args
  [Benchmark]
  public void PtrField3() => vm.Execute(funcs["ptr_field3"], CALLS);

  [Benchmark]
  public void NativePtrVar() => vm.Execute(funcs["native_ptr_var"], CALLS);

  [Benchmark]
  public void NativePtrField() => vm.Execute(funcs["native_ptr_field"], CALLS);
}
