using System;
using System.Reflection;
using bhl;
using bhl.spike.clr;
using Xunit;

//The seam that makes the two backends interchangeable: a compiled func keeps its plain C#
//signature for compiled callers, and gains a Val stack entry point the VM can call - the same
//shape a native binding has. A compiled module can then register itself as one
public class TestCLRValSeam : BHL_TestBase
{
  MethodInfo Seam(string bhl, string fn)
  {
    var ts = new Types();
    var res = Parse(bhl, ts, throw_errors: true).result;
    var src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, vm_seam: true);
    var t = TestCLREmitter.CompileCs(src).GetType("BhlScript");
    return t.GetMethod("__vm_" + fn, BindingFlags.Public | BindingFlags.Static);
  }

  //drives a seam the way the VM's CallNative does: args pushed left to right, anything the
  //func returns left on the stack. A Val is a struct, so what's left is told by the stack
  //pointer rather than by a null
  static VM.ExecState CallThroughSeam(MethodInfo seam, params Val[] args)
  {
    var vm = new VM(new Types(), null);
    var exec = new VM.ExecState(1, 1, 16) { vm = vm };
    for(int i = 0; i < args.Length; ++i)
      exec.stack.Push(args[i]);

    //a plain func is not a coroutine, so the seam hands nothing back to drive
    Assert.Null(seam.Invoke(null, new object[] { exec, new FuncArgsInfo(args.Length) }));

    return exec;
  }

  [Fact]
  public void TestScalarsCrossTheSeam()
  {
    string bhl = @"
    func int add(int a, int b) {
      return a + b
    }
    ";

    var seam = Seam(bhl, "add");
    Assert.NotNull(seam);

    var exec = CallThroughSeam(seam, Val.NewInt(40), Val.NewInt(2));
    Assert.Equal(1, exec.stack.sp);
    Assert.Equal(42, exec.stack.Pop().num);
  }

  //the order matters: the VM pushes left to right, so a seam popping naively would swap them
  [Fact]
  public void TestArgumentOrderIsPreserved()
  {
    string bhl = @"
    func int sub(int a, int b) {
      return a - b
    }
    ";

    var exec = CallThroughSeam(Seam(bhl, "sub"), Val.NewInt(10), Val.NewInt(3));
    Assert.Equal(7, exec.stack.Pop().num);
  }

  [Fact]
  public void TestStringAndBoolCross()
  {
    string bhl = @"
    func string pick(bool c, string a, string b) {
      if(c) {
        return a
      }
      return b
    }
    ";

    var exec = CallThroughSeam(Seam(bhl, "pick"),
      Val.NewBool(false), Val.NewStr("yes"), Val.NewStr("no"));
    Assert.Equal("no", exec.stack.Pop().str);
  }

  [Fact]
  public void TestFloatCrosses()
  {
    string bhl = @"
    func float half(float v) {
      return v / 2
    }
    ";

    var exec = CallThroughSeam(Seam(bhl, "half"), Val.NewFlt(5));
    Assert.Equal(2.5, exec.stack.Pop().num);
  }

  [Fact]
  public void TestVoidLeavesNothingBehind()
  {
    string bhl = @"
    func nothing(int v) {
    }
    ";

    //nothing returned means nothing left behind: the arg is consumed and the stack is as
    //it was before the call
    Assert.Equal(0, CallThroughSeam(Seam(bhl, "nothing"), Val.NewInt(1)).stack.sp);
  }

  //a signature that can't cross yet keeps its plain entry point and gains no seam, rather
  //than getting one which marshals something wrongly
  [Fact]
  public void TestASignatureThatCannotCrossGetsNoSeam()
  {
    string bhl = @"
    func []int make() {
      return [1, 2]
    }
    ";

    Assert.Null(Seam(bhl, "make"));
  }
}
