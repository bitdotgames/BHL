using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using bhl;
using bhl.spike.clr;

// Runs the whole test suite's BHL through the emitter as well as the VM. Every test that
// builds a VM from source is a program with a known meaning, which makes the suite a corpus
// far wider than any one game's code - so each one is emitted, compiled and, where the entry
// point allows, run and compared.
//
// Opt in with BHL_CLR_DIFF=<file>, which is where the outcomes are tallied. Off, the hooks
// cost one null check.
public static class ClrDiff
{
  public static string log_path = Environment.GetEnvironmentVariable("BHL_CLR_DIFF");
  public static bool on { get { return log_path != null; } }

  //NOTE: running the generated code means running its natives too, and a test's trace writes
  //      into the very buffer the test is about to assert on - so comparing results is a mode
  //      of its own, where a test asserting on a side effect is expected to fail
  public static bool run =
    Environment.GetEnvironmentVariable("BHL_CLR_DIFF_RUN") != null;

  //NOTE: a VM built from an already compiled module is not the program that was emitted -
  //      without this, an Execute on one is compared against whatever was emitted last
  public static bool expect;

  public static void Clear()
  {
    _gen = null;
    _what = null;
  }

  //NOTE: what the last MakeVM produced, for the Execute that follows it
  static Type _gen;
  static Types _ts;
  static Namespace _ns;
  //NOTE: the program itself, so the comparison can run it in a VM of its own - the test's VM
  //      may have been poked at, run more than once, or share state with the test before it
  static string _src;
  static Action<Types> _ts_fn;
  static HashSet<string> _defines;
  static bool _busy;
  static string _why;
  //NOTE: enough of the program to find it again among a few thousand tests
  static string _what;

  static void Note(string outcome, string detail = null)
  {
    File.AppendAllText(log_path, outcome + (detail == null ? "" : "\t" + detail) + "\n");
  }

  //NOTE: never throws into the test - a program the emitter can't do yet is an outcome, not
  //      a failure of the test that happened to carry it
  public static void Emitted(string bhl, Action<Types> ts_fn, HashSet<string> defines)
  {
    if(_busy)
      return;

    _gen = null;
    _why = null;
    _src = bhl;
    _ts_fn = ts_fn;
    _defines = defines;
    //NOTE: enough to tell two tests apart, which three lines of a preamble do not
    _what = string.Join(" | ", bhl.Split('\n')
      .Select(l => l.Trim()).Where(l => l.Length > 0));
    if(_what.Length > 400)
      _what = _what.Substring(0, 400);

    string src = null;
    try
    {
      var ts = new Types();
      ts_fn?.Invoke(ts);
      _ts = ts;

      var res = new BHL_TestBase().Parse(bhl, ts, defines: defines).result;
      if(res.errors.Count > 0)
      {
        Note("parse_errors");
        return;
      }

      _ns = res.module.ns;
      src = CsEmitter.Emit(res.ast, "BhlScript", res.module.ns, NativeManifest.FromTypes(ts));
    }
    catch(CsEmitter.NotSupported e)
    {
      Note("not_supported", e.Message + "\t" + _what);
      return;
    }
    catch(Exception e)
    {
      Note("emit_threw", e.GetType().Name + ": " + Short(e.Message) + "\t" + _what);
      return;
    }

    try
    {
      _gen = TestCLREmitter.CompileCs(src).GetType("BhlScript");
      //NOTE: the generated code looks its natives up once, the way a host would
      TestCLREmitter.BindNatives(_gen, _ts, _ns);
      BhlRuntime.Natives.exec = new VM.ExecState();
      Note("compiled");
    }
    catch(Exception e)
    {
      _gen = null;
      //NOTE: binding the natives is reflection, so its own failure arrives wrapped - and it
      //      is a different thing from the generated C# not compiling
      var real = e.InnerException ?? e;
      _why = Short(real.Message);
      Note(e is System.Reflection.TargetInvocationException ? "bind_failed" : "cs_errors",
        _why + "\t" + _what);
    }
  }

  //NOTE: the same entry point the VM just ran, with the same arguments
  public static void Ran(string fn_name, Val[] args, VM.Fiber fb)
  {
    if(_gen == null || !run || _busy)
      return;

    //NOTE: only the first run of a program is a fair comparison - a second one starts from
    //      whatever the first left in the module's variables
    var gen = _gen;
    _gen = null;

    //NOTE: the test's own VM is not the reference - it may have been poked at before this
    //      ran. A VM made here has seen nothing but the program
    _busy = true;
    try
    {
      var host = new BHL_TestBase();
      var vm = host.MakeVM(_src, _ts_fn, defines: _defines);
      fb = host.Execute(vm, fn_name, args);
      //NOTE: a binding that pools a coroutine reaches for the VM, the way a host gives it one
      BhlRuntime.Natives.vm = vm;
    }
    catch(Exception e)
    {
      Note("vm_threw", Short(e.Message));
      return;
    }
    finally
    {
      _busy = false;
    }

    var m = gen.GetMethod(fn_name);
    if(m == null)
    {
      Note("no_entry", fn_name);
      return;
    }

    var ps = m.GetParameters();
    //NOTE: a coro takes a Ret, and only its own arguments can be filled from here
    bool coro = ps.Length > 0 && ps[ps.Length - 1].ParameterType == typeof(BhlRuntime.Ret);
    int want = ps.Length - (coro ? 1 : 0);
    if(want != (args?.Length ?? 0))
    {
      Note("args_differ", fn_name);
      return;
    }

    object[] boxed;
    try
    {
      boxed = new object[ps.Length];
      for(int i = 0; i < want; ++i)
        boxed[i] = Convert.ChangeType(ValOf(args[i]), ps[i].ParameterType);
      if(coro)
        boxed[ps.Length - 1] = new BhlRuntime.Ret();
    }
    catch(Exception)
    {
      Note("args_unmappable", fn_name);
      return;
    }

    //NOTE: a tuple leaves several values behind and a Ret carries only a number, so those
    //      two are out of this harness's reach rather than disagreements
    if(fb.Stack.sp > 1)
    {
      Note("multi_value", fn_name);
      return;
    }
    if(coro && fb.Stack.sp > 0 && fb.Stack.Peek().type == Types.String)
    {
      Note("coro_string", fn_name);
      return;
    }

    //NOTE: the VM is the reference - with no value left there is nothing to compare against
    if(fb.Stack.sp == 0)
    {
      Note("no_value", fn_name);
      return;
    }

    string vm_res = Str(fb.Stack.Peek());

    try
    {
      object got = m.Invoke(null, boxed);
      string cs_res;
      if(coro)
      {
        var ret = (BhlRuntime.Ret)boxed[ps.Length - 1];
        BhlRuntime.Run((System.Collections.Generic.IEnumerator<BhlRuntime.Tick>)got, ret);
        cs_res = Num(ret.val);
      }
      else
        cs_res = got == null ? "" : Str(got);

      //NOTE: an object on either side is out of reach here - a Val and a class instance
      //      have no spelling this can line up
      if(cs_res.StartsWith("?:") || vm_res.StartsWith("?:"))
      {
        Note("object_result", fn_name);
        return;
      }

      Note(vm_res == cs_res ? "same" : "differs",
        fn_name + "(" + string.Join(",", (args ?? new Val[0]).Select(a => Str(a))) + ")" +
        " vm=" + vm_res + " cs=" + cs_res + "\t" + _what);
    }
    catch(Exception e)
    {
      Note("run_threw", fn_name + " " + Short((e.InnerException ?? e).Message) + "\t" + _what);
    }
  }

  static object ValOf(Val v)
  {
    if(v.type == Types.String) return v.str;
    if(v.type == Types.Bool) return v.bval;
    return v.num;
  }

  //NOTE: one spelling for both sides - a bool reads as a number, which is what a Ret can
  //      carry back from a coro
  static string Str(Val v)
  {
    if(v.type == Types.String) return "s:" + Short(v.str);
    if(v.type == Types.Bool) return Num(v.bval ? 1 : 0);
    return Num(v.num);
  }

  static string Str(object o)
  {
    if(o is string s) return "s:" + Short(s);
    if(o is bool b) return Num(b ? 1 : 0);
    try { return Num(Convert.ToDouble(o)); } catch(Exception) { return "?:" + o.GetType().Name; }
  }

  static string Num(double d)
  {
    return d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
  }

  static string Short(string s)
  {
    s = (s ?? "").Replace("\n", " ").Replace("\t", " ");
    return s.Length > 160 ? s.Substring(0, 160) : s;
  }
}
