#define BHL_STACKTRACE
//#define ENABLE_IL2CPP
//BHL_IL2CPP_FUNC_PTR: dispatch through 'delegate*' under IL2CPP as everywhere else, rather
//than the managed delegate a project pays per opcode. Opt in - it needs an IL2CPP that
//emits calli, and the build says so outright if it does not
//#define BHL_USE_OPCODE_SWITCH
//BHL_OPCODE_STATS: count executed opcodes and adjacent pairs, see VM.OpcodeStats.Dump()
//#define BHL_OPCODE_STATS
//BHL_PROFILER: report script functions, native calls and coroutine ticks to VM.profiler
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl
{

public enum UpvalMode
{
  STRONG = 0,
  COPY   = 1
}

public partial class VM
{
  ExecState[] script_executors = new ExecState[] { new (), new () };
  int script_executor_idx = -1;
  int script_executors_count = 0;

  //for inspection
  public ExecState[] ScriptExecutors => script_executors;

  //NOTE: why -2? we reserve some space before int.MaxValue so that
  //      increasing some ip couple of times after it was assigned
  //      a 'STOP_IP' value won't overflow int.MaxValue
  public const int STOP_IP = int.MaxValue - 2;
  public const int EXIT_FRAME_IP = STOP_IP - 1;

  public delegate void ClassCreator(VM.ExecState exec, ref Val res, IType type);

  public class DeferSupport
  {
    public DeferBlock[] blocks = new DeferBlock[1];
    public int count;

    [MethodImpl (MethodImplOptions.AggressiveInlining)]
    public ref DeferBlock Add()
    {
      if(count == blocks.Length)
        Array.Resize(ref blocks, count << 1);
      return ref blocks[count++];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ExitScope(VM.ExecState exec)
    {
      var coro_orig = exec.coroutine;
      for(int i = count; i-- > 0;)
      {
        exec.coroutine = null;
        blocks[i].Execute(exec);
      }
      exec.coroutine = coro_orig;
      count = 0;
    }
  }

  public struct Region
  {
    public int frame_idx;

    public DeferSupport defers;

    //NOTE: if current ip is not within *inclusive* range of these values
    //      the frame context execution is considered to be done
    public int min_ip;
    public int max_ip;
  }

#if BHL_OPCODE_STATS
  //NOTE: counters are per thread and merged on Dump(), a pair never spans two Execute() calls.
  //      A callee's Frame opcode is not counted: CallLocal and friends enter the frame inline
  public static class OpcodeStats
  {
    const int N = (int)Opcodes.MAX;

    [ThreadStatic]
    static long[] counts;
    static readonly List<long[]> all_counts = new List<long[]>();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Hit(ref int prev, int opcode)
    {
      var c = counts ?? Init();
      ++c[opcode];
      if(prev >= 0)
        ++c[N + prev * N + opcode];
      prev = opcode;
    }

    static long[] Init()
    {
      var c = counts = new long[N + N * N];
      lock(all_counts)
        all_counts.Add(c);
      return c;
    }

    public static void Reset()
    {
      lock(all_counts)
        foreach(var c in all_counts)
          Array.Clear(c, 0, c.Length);
    }

    public static string Dump(int top_pairs = 60)
    {
      var sum = new long[N + N * N];
      lock(all_counts)
        foreach(var c in all_counts)
          for(int i = 0; i < sum.Length; ++i)
            sum[i] += c[i];

      long total = 0;
      for(int i = 0; i < N; ++i)
        total += sum[i];

      var idxs = new List<int>();
      for(int i = 0; i < sum.Length; ++i)
        if(sum[i] > 0)
          idxs.Add(i);
      idxs.Sort((a, b) => sum[b].CompareTo(sum[a]));

      var sb = new System.Text.StringBuilder();
      sb.Append("opcodes executed: ").Append(total).Append('\n');
      foreach(int i in idxs)
        if(i < N)
          Line(sb, sum[i], total, ((Opcodes)i).ToString());

      sb.Append("pairs:\n");
      int pairs = 0;
      foreach(int i in idxs)
        if(i >= N && pairs++ < top_pairs)
          Line(sb, sum[i], total, (Opcodes)((i - N) / N) + " " + (Opcodes)((i - N) % N));

      return sb.ToString();
    }

    static void Line(System.Text.StringBuilder sb, long count, long total, string name)
    {
      sb.Append(count.ToString().PadLeft(12)).Append(' ')
        .Append((100.0 * count / total).ToString("F1", System.Globalization.CultureInfo.InvariantCulture).PadLeft(5)).Append("%  ")
        .Append(name).Append('\n');
    }
  }
#endif

#if BHL_PROFILER
  public IProfiler profiler;

  Dictionary<Module, Dictionary<int, string>> prof_func_names = new Dictionary<Module, Dictionary<int, string>>();
  Dictionary<Type, string> prof_type_names = new Dictionary<Type, string>();

  internal string ProfName(ref Frame frame)
  {
    //a fiber started on a native function has a frame without code
    if(frame.start_ip == EXIT_FRAME_IP)
      return "<native>";

    if(!prof_func_names.TryGetValue(frame.module, out var names))
      prof_func_names[frame.module] = names = new Dictionary<int, string>();
    if(!names.TryGetValue(frame.start_ip, out var name))
    {
      var fs = frame.module.decl.TryMapIp2Func(frame.start_ip);
      name = fs != null
        ? fs.GetFullTypePath().ToString()
        : "lambda@" + frame.module.name + ".bhl:" + frame.module.decl.compiled.ip2src_line.TryMap(frame.start_ip);
      names[frame.start_ip] = name;
    }
    return name;
  }

  internal string ProfName(Coroutine coro)
  {
    var type = coro.GetType();
    if(!prof_type_names.TryGetValue(type, out var name))
      prof_type_names[type] = name = type.Name;
    return name;
  }
#endif

  ExecState init_exec = new ExecState();

  public static readonly Val Null = Val.NewObj(null, Types.Null);
  public static readonly Val True = Val.NewBool(true);
  public static readonly Val False = Val.NewBool(false);

  void ExecInitByteCode(Module module)
  {
    if((module.decl.compiled.initcode?.Length ?? 0) == 0)
      return;

    init_exec.vm = this;
    init_exec.status = BHS.SUCCESS;
    init_exec.ip = 0;
    ref var init_frame = ref init_exec.PushFrame();
    init_frame.InitForModuleInit(module);
    //NOTE: here's the trick, init frame operates on global vars instead of locals
    init_exec.stack = module.gvars;
    //NOTE: need to setup the temporary stack offset
    init_exec.stack.sp = module.decl.local_gvars_num;
    init_frame.locals = init_exec.stack;
    init_frame.locals_offset = 0;
    init_exec.PushRegion(0, 0, module.decl.compiled.initcode.Length - 1);

    try
    {
      while(init_exec.regions_count > 0)
      {
        init_exec.ExecuteOnce(debugger);
        if(init_exec.status == BHS.RUNNING)
          throw new Exception("Invalid state in init mode: " + init_exec.status);
      }
    }
    catch(Exception)
    {
      init_exec.Abort();
      throw;
    }
    --init_exec.frames_count;
    if(init_exec.frames_count > 0)
      throw new Exception("Invalid amount of frames in init mode: " + init_exec.frames_count);
  }

  void ExecModuleInitFunc(Module module)
  {
    if(module.decl.compiled.init_func_idx == -1)
      return;

    Execute(module.decl.func_index[module.decl.compiled.init_func_idx]);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  static internal void CallFrame(ExecState exec, ref Frame frame, int frame_idx)
  {
    //let's remember ip to return to
    frame.return_ip = exec.ip;
    frame.region_offset_idx = exec.regions_count;
    exec.PushRegion(frame_idx);
    //since ip will be incremented below we decrement it intentionally here
    exec.ip = frame.start_ip - 1;
  }

  // Combined CallFrame + OpcodeEnterFrame: the Frame opcode is always the first
  // instruction of every script function (at func_ip). Its two operands are at
  // func_ip+1 (locals_vars_num) and func_ip+2 (return_vars_num). Reading them here
  // and doing the frame setup inline saves one full ExecuteOnce iteration per call.
  // After this returns, the dispatch loop's ++ip lands on func_ip+3 (first real opcode).
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  static internal unsafe void CallFrameAndEnterFrame(ExecState exec, ref Frame new_frame, int new_frame_idx, byte* callee_bytes, int func_ip, FuncArgsInfo args_info)
  {
    new_frame.return_ip = exec.ip;
    new_frame.region_offset_idx = exec.regions_count;
    exec.PushRegion(new_frame_idx);

    int locals_vars_num = callee_bytes[func_ip + 1];
    int return_vars_num = callee_bytes[func_ip + 2];

    new_frame.locals_vars_num = locals_vars_num;
    new_frame.return_vars_num = return_vars_num;

    var stack = exec.stack;
    int args_num = args_info.CountArgs();
    new_frame.locals_offset = stack.sp - args_num;
    new_frame.locals = stack;

    int rest_local_vars_num = locals_vars_num - args_num;
    stack.Reserve(rest_local_vars_num);
    stack.sp += rest_local_vars_num;

    exec.ip = func_ip + 2;
  }

  //NOTE: returns whether further execution should be stopped and
  //      status returned immediately (e.g in case of RUNNING or FAILURE)
  //      returns false if execution completed immediately
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  static bool CallNative(ExecState exec, FuncSymbolNative native, uint args_bits)
  {
#if BHL_PROFILER
    var prof = exec.prof;
    if(prof != null)
    {
      prof.Begin(native.name, ProfilerSample.Native);
      ++exec.prof_opened;
    }
#endif
    var new_coroutine = native.cb(exec, new FuncArgsInfo(args_bits));
#if BHL_PROFILER
    if(prof != null)
    {
      prof.End();
      --exec.prof_opened;
    }
#endif

    if(new_coroutine != null)
    {
      //NOTE: since there's a new coroutine we want to skip ip incrementing
      //      which happens below and proceed right to the execution of
      //      the new coroutine
      exec.coroutine = new_coroutine;
      return true;
    }
    else if(exec.status != BHS.SUCCESS)
      return true;
    else
      return false;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  static void ExecuteCoroutine(ref Region region, ExecState exec)
  {
    exec.status = BHS.SUCCESS;
    //NOTE: optimistically stepping forward so that for simple
    //      bindings you won't forget to do it
    ++exec.ip;
#if BHL_PROFILER
    var prof = exec.prof;
    if(prof != null)
    {
      prof.Begin(exec.vm.ProfName(exec.coroutine), ProfilerSample.Coroutine);
      ++exec.prof_opened;
    }
#endif
    exec.coroutine.Tick(exec);
#if BHL_PROFILER
    if(prof != null)
    {
      prof.End();
      --exec.prof_opened;
    }
#endif

    if(exec.status == BHS.RUNNING)
    {
      --exec.ip;
    }
    else if(exec.status == BHS.FAILURE)
    {
      CoroutinePool.Del(exec, exec.coroutine);
      exec.coroutine = null;

      exec.ip = EXIT_FRAME_IP - 1;

      if(region.defers != null && region.defers.count > 0)
        region.defers.ExitScope(exec);
      --exec.regions_count;
    }
    else if(exec.status == BHS.SUCCESS)
    {
      CoroutinePool.Del(exec, exec.coroutine);
      exec.coroutine = null;
    }
    else
      throw new Exception("Bad status: " + exec.status);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  internal static void InitDefaultVal(IType type, ref Val v)
  {
    v = default;
    v.type = type;
    //TODO: make every type responsible for this, string included
    if(type == Types.String)
      v.obj = "";
    else if(type is ClassSymbolNative cn && cn.default_init != null)
      cn.default_init(null, ref v, cn);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public ValStack Execute(FuncSymbolScript fs)
  {
    var vals = new StackList<Val>();
    return Execute(fs, new FuncArgsInfo(0u), ref vals);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public ValStack Execute(FuncSymbolScript fs, StackList<Val> args)
  {
    return Execute(fs, new FuncArgsInfo(args.Count), ref args);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public ValStack Execute(FuncSymbolScript fs, FuncArgsInfo args_info, StackList<Val> args)
  {
    return Execute(fs, args_info, ref args);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public ValStack Execute(FuncSymbolScript fs, FuncArgsInfo args_info, ref StackList<Val> args)
  {
    if(++script_executor_idx == script_executors_count)
    {
      if(script_executors_count == script_executors.Length)
        Array.Resize(ref script_executors, script_executors_count << 1);
      script_executors[script_executors_count++] = new ExecState();
    }
    var exec = script_executors[script_executor_idx];
    try
    {
      return Execute(exec, fs, args_info, ref args);
    }
    finally
    {
      --script_executor_idx;
    }
  }

  ValStack Execute(ExecState exec, FuncSymbolScript fs, FuncArgsInfo args_info,  /*less copying*/ref StackList<Val> args)
  {
    exec.vm = this;

    var stack = exec.stack;

    //NOTE: let's clean the stack from previous any non popped results
    //      (we keep it around just in case someone forgot to pop it after successful execution)
    stack.ClearAndRelease();

    //NOTE: we push arguments using their 'natural' order since
    //      they are located exactly in this order in Frame's
    //      local arguments (stack is a part of contiguous memory)
    for(int i = 0; i < args.Count; ++i)
    {
      ref Val v = ref stack.Push();
      v = args[i];
    }

    int frame_idx = exec.frames_count;
    ref var frame = ref exec.PushFrame();
    frame.args_info = args_info;
    frame.InitWithModule(modules_by_id[fs._module.id], fs._ip_addr);
    exec.PushFrameRegion(ref frame, frame_idx);

#if BHL_STACKTRACE
    try
#endif
    {
      exec.Execute();
    }
#if BHL_STACKTRACE
    catch(Exception e)
    {
      var trace = new List<VM.TraceItem>();
      try
      {
        exec.GetStackTrace(trace);
      }
      catch(Exception)
      {
      }
      exec.Abort();
      throw new Error(trace, e);
    }
#endif

    if(exec.status == BHS.RUNNING)
    {
      //NOTE: leaving frames/regions/coroutine dangling would corrupt this pooled exec
      //      for its next reuse - tear it down properly before throwing
      exec.ExitFrames();
      throw new Exception($"Not expected to be running: {fs}");
    }

    return stack;
  }

  //NOTE: This class represents an active execution unit in VM.
  //      VM needs an active ExecState during Tick-ing.
  //
  //      ExecState contains stack of Frames and code regions,
  //      continuous Val stack
  //
  //      (Fiber contains an ExecState, each paral branch
  //      contains its own ExecState)
  public class ExecState
  {
#if ENABLE_IL2CPP && !BHL_IL2CPP_FUNC_PTR
    unsafe delegate void OpHandler(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes);
    static readonly OpHandler[] op_handlers =  new OpHandler[(int)Opcodes.MAX];
#else
    static readonly unsafe delegate*<VM, ExecState, ref Region, ref Frame, byte*, void>[] op_handlers =
      new delegate*<VM, ExecState, ref Region, ref Frame, byte*, void>[(int)Opcodes.MAX];
#endif

    public BHS status = BHS.NONE;

    public VM vm;
    public Fiber fiber;
    public ExecState parent;

    internal int ip;
    internal Coroutine coroutine;

    public Region[] regions;
    public int regions_count = 0;

    public ValStack stack;

    public Frame[] frames;
    public int frames_count = 0;

    public int self_val_idx;
#if BHL_OPCODE_STATS
    int stats_prev_opcode;
#endif
#if BHL_PROFILER
    //set while a profiled Execute() runs
    internal IProfiler prof;
    //native and coroutine samples not closed yet
    internal int prof_opened;
    int prof_depth;
    //frames having an open sample
    int prof_frames;
    //frames which had a sample in an earlier Execute()
    internal int prof_seen;
#endif
    public ValStack self_val_vals;

    static ExecState()
    {
      InitOpcodeHandlers();
    }

    //NOTE: a scalar is cast only from a scalar, e.g. an 'any' holding a string or an object isn't
    //      turned into 0; a value without a type or of 'any' (made by native code) isn't checked
    static void CheckScalarCast(Val val, IType cast_type)
    {
      var type = val.type;
      if(type != null && type != Types.Any && !Types.IsScalar(type))
        throw new Exception("Invalid type cast: type '" + type.GetName() + "' can't be cast to '" + cast_type.GetName() + "'");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Cast(ref Val val, IType cast_type, bool force_type)
    {
      if(cast_type == Types.Int)
      {
        CheckScalarCast(val, cast_type);
        val._refc?.Release();
        val = Val.NewNum((long)val.num);
      }
      else if(cast_type == Types.Float)
      {
        CheckScalarCast(val, cast_type);
        val._refc?.Release();
        val = Val.NewFlt(val.num);
      }
      else if(cast_type == Types.Bool)
      {
        CheckScalarCast(val, cast_type);
        val._refc?.Release();
        val = Val.NewBool(val.num != 0);
      }
      else if(cast_type is EnumSymbol)
      {
        CheckScalarCast(val, cast_type);
        if(force_type)
          val.type = cast_type;
      }
      else if(cast_type == Types.String && val.type != Types.String)
      {
        CheckScalarCast(val, cast_type);
        val._refc?.Release();
        val = Val.NewStr(
          val.num.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
      }
      else
      {
        //NOTE: extra type check in case cast type is instantiable object (e.g class)
        if(val.obj != null && cast_type is IInstantiable && !Types.Is(val, cast_type))
          throw new Exception("Invalid type cast: type '" + val.type + "' can't be cast to '" + cast_type + "'");
        if(force_type)
          val.type = cast_type;
      }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void CastOrNull(ref Val val, IType as_type, bool force_type)
    {
      if(Types.Is(val, as_type))
      {
        if(force_type)
          val.type = as_type;
      }
      else
      {
        val._refc?.Release();
        val = Null;
      }
    }

    //NOTE: replaces what knows T on top of the stack with the actual type
    static IType PopOwnType(ExecState exec, ref Frame frame, int type_idx, out bool force_type)
    {
      exec.stack.Pop(out var self);
      var type = Generics.ResolveOwnType(self, frame.type_refs[type_idx]);
      self._refc?.Release();
      //the same as in ANTLR_Processor.NeedToForceCastType(..)
      force_type = type is ClassSymbolNative || type is InterfaceSymbolNative;
      return type;
    }

    public ExecState(
      int regions_capacity = 32,
      int frames_capacity = 16,
      int stack_capacity = 32
    )
    {
      regions = new Region[regions_capacity];
      frames = new Frame[frames_capacity];
      stack = new ValStack(stack_capacity);
    }

    [MethodImpl (MethodImplOptions.AggressiveInlining)]
    public ref Frame PushFrame()
    {
      if(frames_count == frames.Length)
        Array.Resize(ref frames, frames_count << 1);

      return ref frames[frames_count++];
    }

    [MethodImpl (MethodImplOptions.AggressiveInlining)]
    public ref Region PushRegion(int frame_idx, int min_ip = -1, int max_ip = STOP_IP)
    {
      if(regions_count == regions.Length)
        Array.Resize(ref regions, regions_count << 1);

      ref var region = ref regions[regions_count++];
      region.frame_idx = frame_idx;
      region.min_ip = min_ip;
      region.max_ip = max_ip;
      return ref region;
    }

    static void TraverseCallStack(
      List<VM.Frame> calls,
      ExecState exec,
      ref ExecState deepest,
      ICoroutine coro,
      int frame_offset = 0
    )
    {
      if(exec != null)
      {
        for(int i = frame_offset; i < exec.frames_count; ++i)
          calls.Add(exec.frames[i]);

        deepest = exec;
      }

      if(coro is ParalBranchBlock bi)
        TraverseCallStack(calls, bi.exec, ref deepest, bi.exec.coroutine, 1);
      else if(coro is ParalBlock pi && pi.i < pi.branches.Count)
        TraverseCallStack(calls, null, ref deepest, pi.branches[pi.i], frame_offset);
      else if(coro is ParalAllBlock pai && pai.i < pai.branches.Count)
        TraverseCallStack(calls, null, ref deepest, pai.branches[pai.i], frame_offset);
    }

    public void GetStackTrace(List<VM.TraceItem> info)
    {
      ExecState top = this;
      while(top.parent != null)
        top = top.parent;

      top.GetStackTraceFromTop(info);
    }

    void GetStackTraceFromTop(List<VM.TraceItem> info)
    {
      var calls = new List<VM.Frame>();
      ExecState deepest = null;
      TraverseCallStack(calls, this, ref deepest, coroutine);

      for(int i = 0; i < calls.Count; ++i)
      {
        var frm = calls[i];

        var item = new TraceItem();

        //NOTE: information about frame ip is taken from the 'next' frame, however
        //      for the last frame we have a special case. In this case there's no
        //      'next' frame and we should consider using current ip
        if(i == calls.Count - 1)
        {
          item.ip = deepest.ip;
        }
        else
        {
          //NOTE: retrieving last ip for the current Frame which
          //      turns out to be return_ip assigned to the next Frame
          var next = calls[i + 1];
          item.ip = next.return_ip;
        }

        if(frm.module != null)
        {
          var fsymb = frm.module.decl.TryMapIp2Func(calls[i].start_ip);
          //NOTE: if symbol is missing let's write at least the module
          if(fsymb == null)
            item.file = frm.module.name + ".bhl";
          else
            item.file = fsymb.GetModule()?.name + ".bhl";
          item.func = fsymb == null ? "?" : fsymb.name;
          item.line = frm.module.decl.compiled.ip2src_line.TryMap(item.ip);
        }
        else
        {
          item.file = "?";
          item.func = "?";
        }

        info.Insert(0, item);
      }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitFrames()
    {
      if(frames_count > 0)
      {
        if(coroutine != null)
        {
          CoroutinePool.Del(this, coroutine);
          coroutine = null;
        }

        for(int i = frames_count; i-- > 0;)
        {
          ref var frame = ref frames[i];

          for(int r = regions_count; r-- > frame.region_offset_idx;)
          {
            ref var tmp_region = ref regions[r];
            if(tmp_region.defers != null && tmp_region.defers.count > 0)
              tmp_region.defers.ExitScope(this);
          }
          regions_count = frame.region_offset_idx;
          --frames_count;
          frame.ReleaseLocals();
        }
        frames_count = 0;
      }
      regions_count = 0;
#if BHL_PROFILER
      prof_seen = 0;
#endif
    }

    //NOTE: after an exception, for the state to be fit for another execution. Defers are run as on a stop,
    //      one which throws as well is dropped: the original error is what matters
    internal void Abort()
    {
      try
      {
        ExitFrames();
      }
      catch(Exception)
      {
        coroutine = null;
        for(int i = 0; i < regions.Length; ++i)
        {
          if(regions[i].defers != null)
            regions[i].defers.count = 0;
        }
        while(frames_count > 0)
          frames[--frames_count].ReleaseLocals();
        regions_count = 0;
      }
      stack.ClearAndRelease();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    //NOTE: for native code: calls a function right away, its arguments are on top of the stack in the natural
    //      order and get replaced with what it returns. What native code needs after the call should stay
    //      on the stack below: that's what is released if the function throws
    public void Call(FuncPtr ptr, int args_num)
    {
      int ip_orig = ip;

      if(ptr.native != null)
      {
        if(CallNative(this, ptr.native, (uint)args_num))
          throw new Exception("Not expected to be running: " + ptr.native);
      }
      else
      {
        int region_idx = regions_count;
        int frame_idx = frames_count;
        ref var frame = ref PushFrame();
        frame.args_info = new FuncArgsInfo(args_num);
        ptr.InitFrame(this, ref frames[regions[region_idx - 1].frame_idx], ref frame);
        CallFrame(this, ref frame, frame_idx);
        ++ip;

        Execute(region_idx);
        if(status != BHS.SUCCESS)
          throw new Exception("Not expected to be running: " + status);
      }

      ip = ip_orig;
    }

    internal void PushFrameRegion(ref Frame frame, int frame_idx)
    {
      ip = frame.start_ip;
      frame.region_offset_idx = regions_count;
      PushRegion(frame_idx);
    }

    internal void PushFrameRegion(ref Frame frame, int frame_idx, StackList <Val> args)
    {
      //NOTE: since variables will be set as local variables
      //      we traverse them in natural order
      for(int i = 0; i < args.Count; ++i)
      {
        ref Val v = ref stack.Push();
        v = args[i];
      }

      PushFrameRegion(ref frame, frame_idx);
    }

    internal void PushFrameRegion(
      FuncSymbolNative fsn,
      ref Frame frame,
      int frame_idx,
      StackList <Val> args
    )
    {
      for(int i = args.Count; i-- > 0;)
      {
        ref Val v = ref stack.Push();
        v = args[i];
      }

      frame.return_vars_num = fsn.GetReturnedArgsNum();
      frame.locals_vars_num = 0;

      PushFrameRegion(ref frame, frame_idx);

      //passing args info as argument
      coroutine = fsn.cb(this, frame.args_info);
      //NOTE: before executing a coroutine VM will increment ip optimistically
      //      but we need it to remain at the same position so that it points at
      //      the fake return opcode
      if(coroutine != null)
        --ip;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Execute(int region_stop_idx = 0)
    {
      status = BHS.SUCCESS;
#if BHL_OPCODE_STATS
      stats_prev_opcode = -1;
#endif

      var debugger = vm.debugger;

#if BHL_PROFILER
      if(vm.profiler != null)
      {
        ExecuteProfiled(vm.profiler, debugger, region_stop_idx);
        return;
      }
#endif

      while(regions_count > region_stop_idx && status == BHS.SUCCESS)
        ExecuteOnce(debugger);
    }

#if BHL_PROFILER
    void ExecuteProfiled(IProfiler p, VMDebugger debugger, int region_stop_idx)
    {
      //frames[0] of a paral branch is a copy of the parent's frame, sampled there
      int first = parent != null ? 1 : 0;
      //Execute() re-enters for a defer block, only the outermost one owns the samples
      if(prof_depth++ == 0)
      {
        prof = p;
        prof_frames = first;
      }
      try
      {
        while(regions_count > region_stop_idx && status == BHS.SUCCESS)
        {
          if(prof_frames != frames_count)
            ProfSyncFrames(p, first);
          ExecuteOnce(debugger);
        }
      }
      finally
      {
        if(--prof_depth == 0)
        {
          for(; prof_opened > 0; --prof_opened)
            p.End();
          for(; prof_frames > first; --prof_frames)
            p.End();
          prof_seen = frames_count;
          prof = null;
        }
      }
    }

    void ProfSyncFrames(IProfiler p, int first)
    {
      for(; prof_frames > frames_count && prof_frames > first; --prof_frames)
      {
        p.End();
        if(prof_seen >= prof_frames)
          prof_seen = prof_frames - 1;
      }
      for(; prof_frames < frames_count; ++prof_frames)
        p.Begin(vm.ProfName(ref frames[prof_frames]), prof_frames < prof_seen ? ProfilerSample.FuncResumed : ProfilerSample.Func);
    }
#endif

    static unsafe void InitOpcodeHandlers()
    {
#if !BHL_USE_OPCODE_SWITCH
#if ENABLE_IL2CPP && !BHL_IL2CPP_FUNC_PTR
      op_handlers[(int)Opcodes.Add] = OpcodeAdd;
      op_handlers[(int)Opcodes.Concat] = OpcodeConcat;
      op_handlers[(int)Opcodes.Sub] = OpcodeSub;
      op_handlers[(int)Opcodes.Div] = OpcodeDiv;
      op_handlers[(int)Opcodes.Mul] = OpcodeMul;
      op_handlers[(int)Opcodes.Equal] = OpcodeEqual;
      op_handlers[(int)Opcodes.EqualScalar] = OpcodeEqualScalar;
      op_handlers[(int)Opcodes.EqualString] = OpcodeEqualString;
      op_handlers[(int)Opcodes.LT] = OpcodeLT;
      op_handlers[(int)Opcodes.LTE] = OpcodeLTE;
      op_handlers[(int)Opcodes.GT] = OpcodeGT;
      op_handlers[(int)Opcodes.GTE] = OpcodeGTE;
      op_handlers[(int)Opcodes.And] = OpcodeAnd;
      op_handlers[(int)Opcodes.Or] = OpcodeOr;
      op_handlers[(int)Opcodes.BitAnd] = OpcodeBitAnd;
      op_handlers[(int)Opcodes.BitOr] = OpcodeBitOr;
      op_handlers[(int)Opcodes.BitShr] = OpcodeBitShr;
      op_handlers[(int)Opcodes.BitShl] = OpcodeBitShl;
      op_handlers[(int)Opcodes.Mod] = OpcodeMod;
      //unary ops
      op_handlers[(int)Opcodes.UnaryNot] = OpcodeUnaryNot;
      op_handlers[(int)Opcodes.UnaryNeg] = OpcodeUnaryNeg;
      op_handlers[(int)Opcodes.UnaryBitNot] = OpcodeUnaryBitNot;

      op_handlers[(int)Opcodes.Constant] = OpcodeConstant;

      op_handlers[(int)Opcodes.TypeCast] = OpcodeTypeCast;
      op_handlers[(int)Opcodes.TypeAs] = OpcodeTypeAs;
      op_handlers[(int)Opcodes.TypeIs] = OpcodeTypeIs;
      op_handlers[(int)Opcodes.Typeof] = OpcodeTypeof;

      //NOTE: Of these 2 only Opcode.Inc is used for incrementing a hidden
      //      variable in foreach loop. Opcode.Dec is not used anywhere.
      //      Maybe they could be used for actual operators for some restricted cases.
      op_handlers[(int)Opcodes.Inc] = OpcodeInc;
      op_handlers[(int)Opcodes.Dec] = OpcodeDec;

      op_handlers[(int)Opcodes.ArrIdx] = OpcodeArrIdx;
      op_handlers[(int)Opcodes.ArrIdxW] = OpcodeArrIdxW;
      op_handlers[(int)Opcodes.ArrAddInplace] = OpcodeArrAddInplace;

      op_handlers[(int)Opcodes.MapIdx] = OpcodeMapIdx;
      op_handlers[(int)Opcodes.MapIdxW] = OpcodeMapIdxW;
      op_handlers[(int)Opcodes.MapAddInplace] = OpcodeMapAddInplace;

      op_handlers[(int)Opcodes.GetVar] = OpcodeGetVar;
      op_handlers[(int)Opcodes.SetVar] = OpcodeSetVar;
      op_handlers[(int)Opcodes.GetVarScalar] = OpcodeGetVarScalar;
      op_handlers[(int)Opcodes.SetVarScalar] = OpcodeSetVarScalar;
      op_handlers[(int)Opcodes.DeclVar] = OpcodeDeclVar;

      op_handlers[(int)Opcodes.MakeRef] = OpcodeMakeRef;
      op_handlers[(int)Opcodes.SetRef] = OpcodeSetRef;
      op_handlers[(int)Opcodes.GetRef] = OpcodeGetRef;
      op_handlers[(int)Opcodes.GetRefScalar] = OpcodeGetRefScalar;

      op_handlers[(int)Opcodes.GetAttr] = OpcodeGetAttr;
      op_handlers[(int)Opcodes.SetAttr] = OpcodeSetAttr;
      op_handlers[(int)Opcodes.GetVarAttr] = OpcodeGetVarAttr;
      op_handlers[(int)Opcodes.SetVarAttr] = OpcodeSetVarAttr;
      op_handlers[(int)Opcodes.SetAttrPeek] = OpcodeSetAttrPeek;
      op_handlers[(int)Opcodes.GetRefAttr] = OpcodeGetRefAttr;
      op_handlers[(int)Opcodes.SetRefAttr] = OpcodeSetRefAttr;
      op_handlers[(int)Opcodes.GetGVarAttr] = OpcodeGetGVarAttr;
      op_handlers[(int)Opcodes.SetGVarAttr] = OpcodeSetGVarAttr;

      op_handlers[(int)Opcodes.GetGVar] = OpcodeGetGVar;
      op_handlers[(int)Opcodes.DeclGVar] = OpcodeDeclGVar;
      op_handlers[(int)Opcodes.SetGVar] = OpcodeSetGVar;
      op_handlers[(int)Opcodes.GetGVarScalar] = OpcodeGetGVarScalar;
      op_handlers[(int)Opcodes.SetGVarScalar] = OpcodeSetGVarScalar;

      op_handlers[(int)Opcodes.Nop] = OpcodeNop;

      op_handlers[(int)Opcodes.Return] = OpcodeReturn;

      op_handlers[(int)Opcodes.GetFuncLocalPtr] = OpcodeGetFuncLocalPtr;
      op_handlers[(int)Opcodes.GetFuncPtr] = OpcodeGetFuncPtr;
      op_handlers[(int)Opcodes.GetFuncNativePtr] = OpcodeGetFuncNativePtr;
      op_handlers[(int)Opcodes.GetFuncIpPtr] = OpcodeGetFuncIpPtr;

      op_handlers[(int)Opcodes.CallLocal] = OpcodeCallLocal;
      op_handlers[(int)Opcodes.CallNative] = OpcodeCallNative;
      op_handlers[(int)Opcodes.Call] = OpcodeCall;
      op_handlers[(int)Opcodes.CallMethod] = OpcodeCallMethod;
      op_handlers[(int)Opcodes.CallMethodNative] = OpcodeCallMethodNative;
      op_handlers[(int)Opcodes.CallMethodVirt] = OpcodeCallMethodVirt;
      op_handlers[(int)Opcodes.CallMethodIface] = OpcodeCallMethodIface;
      op_handlers[(int)Opcodes.CallMethodIfaceNative] = OpcodeCallMethodIfaceNative;
      op_handlers[(int)Opcodes.CallFuncPtr] = OpcodeCallFuncPtr;
      op_handlers[(int)Opcodes.CallFuncPtrInv] = OpcodeCallFuncPtrInv;
      op_handlers[(int)Opcodes.CallVarMethodNative] = OpcodeCallVarMethodNative;
      op_handlers[(int)Opcodes.CallGVarMethodNative] = OpcodeCallGVarMethodNative;

      op_handlers[(int)Opcodes.Frame] = OpcodeEnterFrame;

      op_handlers[(int)Opcodes.SetUpval] = OpcodeSetUpval;

      op_handlers[(int)Opcodes.Pop] = OpcodePop;
      op_handlers[(int)Opcodes.Jump] = OpcodeJump;
      op_handlers[(int)Opcodes.JumpZ] = OpcodeJumpZ;
      op_handlers[(int)Opcodes.JumpPeekZ] = OpcodeJumpPeekZ;
      op_handlers[(int)Opcodes.JumpPeekNZ] = OpcodeJumpPeekNZ;
      op_handlers[(int)Opcodes.JumpNullPop] = OpcodeJumpNullPop;

      op_handlers[(int)Opcodes.DefArg] = OpcodeDefArg;

      op_handlers[(int)Opcodes.Defer] = OpcodeDefer;
      op_handlers[(int)Opcodes.Scope] = OpcodeScope;
      op_handlers[(int)Opcodes.Paral] = OpcodeParal;
      op_handlers[(int)Opcodes.ParalAll] = OpcodeParalAll;

      op_handlers[(int)Opcodes.New] = OpcodeNew;
      op_handlers[(int)Opcodes.NewGeneric] = OpcodeNewGeneric;
      op_handlers[(int)Opcodes.TypeofGeneric] = OpcodeTypeofGeneric;
      op_handlers[(int)Opcodes.TypeCastGeneric] = OpcodeTypeCastGeneric;
      op_handlers[(int)Opcodes.TypeAsGeneric] = OpcodeTypeAsGeneric;
      op_handlers[(int)Opcodes.TypeIsGeneric] = OpcodeTypeIsGeneric;

#else
      //binary ops
      op_handlers[(int)Opcodes.Add] = &OpcodeAdd;
      op_handlers[(int)Opcodes.Concat] = &OpcodeConcat;
      op_handlers[(int)Opcodes.Sub] = &OpcodeSub;
      op_handlers[(int)Opcodes.Div] = &OpcodeDiv;
      op_handlers[(int)Opcodes.Mul] = &OpcodeMul;
      op_handlers[(int)Opcodes.Equal] = &OpcodeEqual;
      op_handlers[(int)Opcodes.EqualScalar] = &OpcodeEqualScalar;
      op_handlers[(int)Opcodes.EqualString] = &OpcodeEqualString;
      op_handlers[(int)Opcodes.LT] = &OpcodeLT;
      op_handlers[(int)Opcodes.LTE] = &OpcodeLTE;
      op_handlers[(int)Opcodes.GT] = &OpcodeGT;
      op_handlers[(int)Opcodes.GTE] = &OpcodeGTE;
      op_handlers[(int)Opcodes.And] = &OpcodeAnd;
      op_handlers[(int)Opcodes.Or] = &OpcodeOr;
      op_handlers[(int)Opcodes.BitAnd] = &OpcodeBitAnd;
      op_handlers[(int)Opcodes.BitOr] = &OpcodeBitOr;
      op_handlers[(int)Opcodes.BitShr] = &OpcodeBitShr;
      op_handlers[(int)Opcodes.BitShl] = &OpcodeBitShl;
      op_handlers[(int)Opcodes.Mod] = &OpcodeMod;
      //unary ops
      op_handlers[(int)Opcodes.UnaryNot] = &OpcodeUnaryNot;
      op_handlers[(int)Opcodes.UnaryNeg] = &OpcodeUnaryNeg;
      op_handlers[(int)Opcodes.UnaryBitNot] = &OpcodeUnaryBitNot;

      op_handlers[(int)Opcodes.Constant] = &OpcodeConstant;

      op_handlers[(int)Opcodes.TypeCast] = &OpcodeTypeCast;
      op_handlers[(int)Opcodes.TypeAs] = &OpcodeTypeAs;
      op_handlers[(int)Opcodes.TypeIs] = &OpcodeTypeIs;
      op_handlers[(int)Opcodes.Typeof] = &OpcodeTypeof;

      //NOTE: Of these 2 only Opcode.Inc is used for incrementing a hidden
      //      variable in foreach loop. Opcode.Dec is not used anywhere.
      //      Maybe they could be used for actual operators for some restricted cases.
      op_handlers[(int)Opcodes.Inc] = &OpcodeInc;
      op_handlers[(int)Opcodes.Dec] = &OpcodeDec;

      op_handlers[(int)Opcodes.ArrIdx] = &OpcodeArrIdx;
      op_handlers[(int)Opcodes.ArrIdxW] = &OpcodeArrIdxW;
      op_handlers[(int)Opcodes.ArrAddInplace] = &OpcodeArrAddInplace;

      op_handlers[(int)Opcodes.MapIdx] = &OpcodeMapIdx;
      op_handlers[(int)Opcodes.MapIdxW] = &OpcodeMapIdxW;
      op_handlers[(int)Opcodes.MapAddInplace] = &OpcodeMapAddInplace;

      op_handlers[(int)Opcodes.GetVar] = &OpcodeGetVar;
      op_handlers[(int)Opcodes.SetVar] = &OpcodeSetVar;
      op_handlers[(int)Opcodes.GetVarScalar] = &OpcodeGetVarScalar;
      op_handlers[(int)Opcodes.SetVarScalar] = &OpcodeSetVarScalar;
      op_handlers[(int)Opcodes.DeclVar] = &OpcodeDeclVar;

      op_handlers[(int)Opcodes.MakeRef] = &OpcodeMakeRef;
      op_handlers[(int)Opcodes.SetRef] = &OpcodeSetRef;
      op_handlers[(int)Opcodes.GetRef] = &OpcodeGetRef;
      op_handlers[(int)Opcodes.GetRefScalar] = &OpcodeGetRefScalar;

      op_handlers[(int)Opcodes.GetAttr] = &OpcodeGetAttr;
      op_handlers[(int)Opcodes.SetAttr] = &OpcodeSetAttr;
      op_handlers[(int)Opcodes.GetVarAttr] = &OpcodeGetVarAttr;
      op_handlers[(int)Opcodes.SetVarAttr] = &OpcodeSetVarAttr;
      op_handlers[(int)Opcodes.SetAttrPeek] = &OpcodeSetAttrPeek;
      op_handlers[(int)Opcodes.GetRefAttr] = &OpcodeGetRefAttr;
      op_handlers[(int)Opcodes.SetRefAttr] = &OpcodeSetRefAttr;
      op_handlers[(int)Opcodes.GetGVarAttr] = &OpcodeGetGVarAttr;
      op_handlers[(int)Opcodes.SetGVarAttr] = &OpcodeSetGVarAttr;

      op_handlers[(int)Opcodes.GetGVar] = &OpcodeGetGVar;
      op_handlers[(int)Opcodes.DeclGVar] = &OpcodeDeclGVar;
      op_handlers[(int)Opcodes.SetGVar] = &OpcodeSetGVar;
      op_handlers[(int)Opcodes.GetGVarScalar] = &OpcodeGetGVarScalar;
      op_handlers[(int)Opcodes.SetGVarScalar] = &OpcodeSetGVarScalar;

      op_handlers[(int)Opcodes.Nop] = &OpcodeNop;

      op_handlers[(int)Opcodes.Return] = &OpcodeReturn;

      op_handlers[(int)Opcodes.GetFuncLocalPtr] = &OpcodeGetFuncLocalPtr;
      op_handlers[(int)Opcodes.GetFuncPtr] = &OpcodeGetFuncPtr;
      op_handlers[(int)Opcodes.GetFuncNativePtr] = &OpcodeGetFuncNativePtr;
      op_handlers[(int)Opcodes.GetFuncIpPtr] = &OpcodeGetFuncIpPtr;

      op_handlers[(int)Opcodes.CallLocal] = &OpcodeCallLocal;
      op_handlers[(int)Opcodes.CallNative] = &OpcodeCallNative;
      op_handlers[(int)Opcodes.Call] = &OpcodeCall;
      op_handlers[(int)Opcodes.CallMethod] = &OpcodeCallMethod;
      op_handlers[(int)Opcodes.CallMethodNative] = &OpcodeCallMethodNative;
      op_handlers[(int)Opcodes.CallMethodVirt] = &OpcodeCallMethodVirt;
      op_handlers[(int)Opcodes.CallMethodIface] = &OpcodeCallMethodIface;
      op_handlers[(int)Opcodes.CallMethodIfaceNative] = &OpcodeCallMethodIfaceNative;
      op_handlers[(int)Opcodes.CallFuncPtr] = &OpcodeCallFuncPtr;
      op_handlers[(int)Opcodes.CallFuncPtrInv] = &OpcodeCallFuncPtrInv;
      op_handlers[(int)Opcodes.CallVarMethodNative] = &OpcodeCallVarMethodNative;
      op_handlers[(int)Opcodes.CallGVarMethodNative] = &OpcodeCallGVarMethodNative;

      op_handlers[(int)Opcodes.Frame] = &OpcodeEnterFrame;

      op_handlers[(int)Opcodes.SetUpval] = &OpcodeSetUpval;

      op_handlers[(int)Opcodes.Pop] = &OpcodePop;
      op_handlers[(int)Opcodes.Jump] = &OpcodeJump;
      op_handlers[(int)Opcodes.JumpZ] = &OpcodeJumpZ;
      op_handlers[(int)Opcodes.JumpPeekZ] = &OpcodeJumpPeekZ;
      op_handlers[(int)Opcodes.JumpPeekNZ] = &OpcodeJumpPeekNZ;
      op_handlers[(int)Opcodes.JumpNullPop] = &OpcodeJumpNullPop;

      op_handlers[(int)Opcodes.DefArg] = &OpcodeDefArg;

      op_handlers[(int)Opcodes.Defer] = &OpcodeDefer;
      op_handlers[(int)Opcodes.Scope] = &OpcodeScope;
      op_handlers[(int)Opcodes.Paral] = &OpcodeParal;
      op_handlers[(int)Opcodes.ParalAll] = &OpcodeParalAll;

      op_handlers[(int)Opcodes.New] = &OpcodeNew;
      op_handlers[(int)Opcodes.NewGeneric] = &OpcodeNewGeneric;
      op_handlers[(int)Opcodes.TypeofGeneric] = &OpcodeTypeofGeneric;
      op_handlers[(int)Opcodes.TypeCastGeneric] = &OpcodeTypeCastGeneric;
      op_handlers[(int)Opcodes.TypeAsGeneric] = &OpcodeTypeAsGeneric;
      op_handlers[(int)Opcodes.TypeIsGeneric] = &OpcodeTypeIsGeneric;

#endif
#endif
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref Val GetSelfRef()
    {
      ref var tmp = ref self_val_vals.vals[self_val_idx];
      if(tmp.type != Types.ValRef)
        return ref tmp;
      else
      {
        ValRef vr = (ValRef)tmp._refc;
        return ref vr.val;
      }
    }

    ////////////////////////////////////////////////////////////////

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal unsafe void ExecuteOnce(VMDebugger debugger = null)
    {
      ref var region = ref regions[regions_count - 1];
      ref var frame = ref frames[region.frame_idx];

      //1. if there's an active coroutine it has priority over simple 'code following' via ip
      if(coroutine != null)
      {
        ExecuteCoroutine(ref region, this);
      }
      //2. are we out of the current region?
      else if(ip < region.min_ip || ip > region.max_ip)
      {
        if(region.defers != null && region.defers.count > 0)
          region.defers.ExitScope(this);
        --regions_count;
      }
      //3. exit frame requested
      else if(ip == EXIT_FRAME_IP)
      {
        int return_ip = frame.return_ip;
        ExitFrame(this, ref frame);
        ip = return_ip + 1;
      }
      else
      {
        var bytes = frame.bytecode;
        var opcode = bytes[ip];
#if UNITY_EDITOR || BHL_DEBUGGER
        debugger?.TryFire(this, ip);
#endif
#if BHL_OPCODE_STATS
        OpcodeStats.Hit(ref stats_prev_opcode, opcode);
#endif
#if !BHL_USE_OPCODE_SWITCH
        op_handlers[opcode](vm, this, ref region,  ref frame, bytes);
        ++ip;
      }
    }
#else
        var _opcode = (Opcodes)opcode;
        var exec = this;
        switch(_opcode)
        {
#endif


#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Constant:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeConstant(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int const_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          ref var cn = ref frame.constants[const_idx];

          ref Val v = ref exec.stack.Push();
          //TODO: what about specialized opcodes for each constant type?
          //v.type = Types.Int;
          //v.num = cn.num;

          switch(cn.type)
          {
            case ConstType.INT:
            {
              v.type = Types.Int;
              v.num = cn.num;
            }
              break;
            case ConstType.BOOL:
            {
              v.type = Types.Bool;
              v.num = cn.num;
            }
              break;
            case ConstType.STR:
            {
              v.type = Types.String;
              v.obj = cn.str;
            }
              break;
            case ConstType.FLT:
            {
              v.type = Types.Float;
              v.num = cn.num;
            }
              break;
            case ConstType.NIL:
            {
              v = Null;
            }
              break;
            default:
              throw new Exception("Bad type");
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif


#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Add:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeAdd(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];
          l_operand.num += r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Sub:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSub(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];
          l_operand.num -= r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Div:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeDiv(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];
          l_operand.num /= r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Mul:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeMul(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];
          l_operand.num *= r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetVar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetVar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref Val new_val = ref exec.stack.Push();
          new_val = frame.locals.vals[frame.locals_offset + local_idx];
          new_val._refc?.Retain();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetVar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetVar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref var new_val = ref exec.stack.vals[--exec.stack.sp];
          ref var current = ref frame.locals.vals[frame.locals_offset + local_idx];
          current._refc?.Release();
          current = new_val;
          new_val._refc = null;
          new_val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetVarScalar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetVarScalar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref Val new_val = ref exec.stack.Push();
          ref var source = ref frame.locals.vals[frame.locals_offset + local_idx];
          //TODO: can we get rid of type setting?
          new_val.type = source.type;
          new_val.num = source.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetVarScalar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetVarScalar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref var new_val = ref exec.stack.vals[--exec.stack.sp];
          ref var dest = ref frame.locals.vals[frame.locals_offset + local_idx];
          //TODO: can we get rid of type setting?
          dest.type = new_val.type;
          dest.num = new_val.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.DeclVar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeDeclVar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          var type = frame.type_refs[type_idx];

          ref var curr = ref frame.locals.vals[frame.locals_offset + local_idx];
          //NOTE: handling case when variables are 're-declared' within the nested loop
          curr._refc?.Release();

          InitDefaultVal(type, ref curr);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.DeclGVar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeDeclGVar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          int type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          var val_ref = ValRef.New(vm);
          InitDefaultVal(frame.type_refs[type_idx], ref val_ref.val);

          ref var val_ref_holder = ref frame.module.gvars.vals[var_idx];
          val_ref_holder._refc?.Release();
          val_ref_holder = new Val { type = Types.ValRef, _refc = val_ref };
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetGVar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetGVar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          ref var new_val = ref exec.stack.vals[--exec.stack.sp];

          ref var val_ref_holder = ref frame.module.gvars.vals[var_idx];
          var val_ref = (ValRef)val_ref_holder._refc;
          val_ref.val._refc?.Release();
          val_ref.val = new_val;
          new_val._refc = null;
          new_val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetGVar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetGVar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          ref var val_ref_holder = ref frame.module.gvars.vals[var_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          ref Val v = ref exec.stack.Push();
          v = val_ref.val;
          v._refc?.Retain();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetGVarScalar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetGVarScalar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          ref var val_ref_holder = ref frame.module.gvars.vals[var_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          ref Val v = ref exec.stack.Push();
          v.type = val_ref.val.type;
          v.num = val_ref.val.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetGVarScalar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetGVarScalar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          ref var new_val = ref exec.stack.vals[--exec.stack.sp];
          ref var val_ref_holder = ref frame.module.gvars.vals[var_idx];
          var val_ref = (ValRef)val_ref_holder._refc;
          val_ref.val.type = new_val.type;
          val_ref.val.num = new_val.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Nop:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeNop(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Frame:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeEnterFrame(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int locals_vars_num = Bytecode.Decode8(bytes, ref exec.ip);
          int return_vars_num = Bytecode.Decode8(bytes, ref exec.ip);

          frame.locals_vars_num = locals_vars_num;
          frame.return_vars_num = return_vars_num;

          //NOTE: it's assumed that refcounted args are pushed with refcounted values
          var stack = exec.stack;

          int args_num = frame.args_info.CountArgs();

          frame.locals_offset = stack.sp - args_num;
          frame.locals = stack;

          //let's reserve space for local variables, however passed variables are
          //already on the stack, let's take that into account
          int rest_local_vars_num = locals_vars_num - args_num;
          stack.Reserve(rest_local_vars_num);
          //temporary stack lives after local variables
          stack.sp += rest_local_vars_num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Return:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeReturn(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          exec.ip = EXIT_FRAME_IP - 1;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Jump:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeJump(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          short offset = (short)Bytecode.Decode16(bytes, ref exec.ip);
          exec.ip += offset;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.JumpZ:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeJumpZ(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int offset = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref Val v = ref exec.stack.vals[--exec.stack.sp];

          if(v.num == 0)
            exec.ip += offset;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.JumpPeekZ:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeJumpPeekZ(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int offset = (int)Bytecode.Decode16(bytes, ref exec.ip);
          if(exec.stack.vals[exec.stack.sp - 1].num != 1)
            exec.ip += offset;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.JumpPeekNZ:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeJumpPeekNZ(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int offset = (int)Bytecode.Decode16(bytes, ref exec.ip);
          if(exec.stack.vals[exec.stack.sp - 1].num == 1)
            exec.ip += offset;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.JumpNullPop:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeJumpNullPop(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int offset = (int)Bytecode.Decode16(bytes, ref exec.ip);
          //NOTE: the receiver of a '?.' link - gone when it holds nothing, and with it the rest
          //      of the chain. The non null case leaves it where the next link expects it
          if(exec.stack.vals[exec.stack.sp - 1].obj == null)
          {
            exec.stack.PopRelease();
            exec.ip += offset;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Concat:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeConcat(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];
          l_operand.obj = (string)l_operand.obj + (string)r_operand.obj;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Pop:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodePop(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          ref var val = ref exec.stack.vals[--exec.stack.sp];
          if(val._refc != null)
          {
            val._refc.Release();
            val._refc = null;
          }

          val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallLocal:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallLocal(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int func_ip = (int)Bytecode.Decode24(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          var args_info = new FuncArgsInfo(args_bits);
          int new_frame_idx = exec.frames_count;
          ref var new_frame = ref exec.PushFrame();
          new_frame.args_info = args_info;
          new_frame.InitWithOrigin(ref frame, func_ip);
          CallFrameAndEnterFrame(exec, ref new_frame, new_frame_idx, bytes, func_ip, args_info);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Call:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCall(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int imported_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          ref var func = ref frame.module._imported_funcs[imported_idx];
          if(func.symb == null)
            throw frame.module.MakeNotLinkedError(imported_idx);
          int func_ip = func.symb._ip_addr;

          int new_frame_idx = exec.frames_count;
          ref var new_frame = ref exec.PushFrame();
          var args_info_call = new FuncArgsInfo(args_bits);
          new_frame.args_info = args_info_call;
          new_frame.InitWithModule(func.module, func_ip);
          CallFrameAndEnterFrame(exec, ref new_frame, new_frame_idx, new_frame.bytecode, func_ip, args_info_call);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallNative:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallNative(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int native_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          var nfunc_symb = frame.module._natives[native_idx];

          if(CallNative(exec, nfunc_symb, args_bits))
          {
            //let's cancel ip incrementing
            --exec.ip;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif


#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallMethod:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallMethod(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int self_idx = exec.stack.sp - (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK) - 1;
          ref var self = ref exec.stack.vals[self_idx];
          //NOTE: taking into account that 'this' is on the stack,
          //      args_bits doesn't include it we have to take it into
          //      account so that during EnterFrame local offsets are
          //      properly calculated
          --exec.stack.sp;

          var class_type = (ClassSymbolScript)self.type;
          var func_symb = (FuncSymbolScript)class_type._all_members[func_idx];

          int new_frame_idx = exec.frames_count;
          ref var new_frame = ref exec.PushFrame();
          var args_info_cm = new FuncArgsInfo(args_bits);
          new_frame.args_info = args_info_cm;
          new_frame.InitWithModule(vm.modules_by_id[func_symb._module.id], func_symb._ip_addr);
          CallFrameAndEnterFrame(exec, ref new_frame, new_frame_idx, new_frame.bytecode, func_symb._ip_addr, args_info_cm);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallMethodNative:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallMethodNative(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int args_num = (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK);
          int self_idx = exec.stack.sp - args_num - 1;
          ref var self = ref exec.stack.vals[self_idx];

          var class_type = (ClassSymbol)self.type;
          var func_symb = (FuncSymbolNative)class_type._all_members[func_idx];

          exec.self_val_idx = self_idx; //passing self idx
          exec.self_val_vals = exec.stack;
          if(CallNative(exec, func_symb, args_bits))
          {
            //let's cancel ip incrementing
            --exec.ip;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallMethodIface:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallMethodIface(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int iface_func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          int iface_type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int self_idx = exec.stack.sp - (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK) - 1;
          ref var self = ref exec.stack.vals[self_idx];
          //NOTE: taking into account that 'this' is on the stack,
          //      args_bits doesn't include it we have to take it into
          //      account so that during EnterFrame local offsets are
          //      properly calculated
          --exec.stack.sp;

          var iface_symb = (InterfaceSymbol)frame.type_refs[iface_type_idx];
          var class_type = (ClassSymbol)self.type;
          var func_symb = (FuncSymbolScript)class_type._itable[iface_symb.type_id][iface_func_idx];

          int new_frame_idx = exec.frames_count;
          ref var new_frame = ref exec.PushFrame();
          var args_info_cmi = new FuncArgsInfo(args_bits);
          new_frame.args_info = args_info_cmi;
          new_frame.InitWithModule(vm.modules_by_id[func_symb._module.id], func_symb._ip_addr);
          CallFrameAndEnterFrame(exec, ref new_frame, new_frame_idx, new_frame.bytecode, func_symb._ip_addr, args_info_cmi);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallMethodIfaceNative:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallMethodIfaceNative(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int iface_func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          int iface_type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int self_idx = exec.stack.sp - (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK) - 1;

          var iface_symb = (InterfaceSymbol)frame.type_refs[iface_type_idx];
          var func_symb = (FuncSymbolNative)iface_symb.members[iface_func_idx];

          exec.self_val_idx = self_idx;
          exec.self_val_vals = exec.stack;
          if(CallNative(exec, func_symb, args_bits))
          {
            //let's cancel ip incrementing
            --exec.ip;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallMethodVirt:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallMethodVirt(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int virt_func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int self_idx = exec.stack.sp - (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK) - 1;
          ref var self = ref exec.stack.vals[self_idx];
          //NOTE: taking into account that 'this' is on the stack,
          //      args_bits doesn't include it we have to take it into
          //      account so that during EnterFrame local offsets are
          //      properly calculated
          --exec.stack.sp;

          var class_type = (ClassSymbol)self.type;
          var func_symb = (FuncSymbolScript)class_type._vtable[virt_func_idx];

          int new_frame_idx = exec.frames_count;
          ref var new_frame = ref exec.PushFrame();
          var args_info_cmv = new FuncArgsInfo(args_bits);
          new_frame.args_info = args_info_cmv;
          new_frame.InitWithModule(vm.modules_by_id[func_symb._module.id], func_symb._ip_addr);
          CallFrameAndEnterFrame(exec, ref new_frame, new_frame_idx, new_frame.bytecode, func_symb._ip_addr, args_info_cmv);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallFuncPtr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallFuncPtr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          exec.stack.Pop(out var val_ptr);
          var ptr = (FuncPtr)val_ptr.obj;

          //checking if it's a native call
          if(ptr.native != null)
          {
            bool return_status = CallNative(exec, ptr.native, args_bits);
            if(return_status)
            {
              //let's cancel ip incrementing
              --exec.ip;
            }
          }
          else
          {
            int new_frame_idx = exec.frames_count;
            ref var new_frame = ref exec.PushFrame();
            new_frame.args_info = new FuncArgsInfo(args_bits);
            ptr.InitFrame(exec, ref frame, ref new_frame);
            CallFrame(exec, ref new_frame, new_frame_idx);
          }

          ptr.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallFuncPtrInv:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallFuncPtrInv(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int args_num = (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK);
          int ptr_idx = exec.stack.sp - args_num - 1;
          var ptr = (FuncPtr)exec.stack.vals[ptr_idx].obj;

          //moving args down the stack, replacing ptr
          Array.Copy(exec.stack.vals, ptr_idx + 1, exec.stack.vals, ptr_idx, args_num);
          ref var tail = ref exec.stack.vals[--exec.stack.sp];
          tail.obj = null;
          tail._refc = null;

          //checking if it's a native call
          if(ptr.native != null)
          {
            bool return_status = CallNative(exec, ptr.native, args_bits);
            if(return_status)
            {
              //let's cancel ip incrementing
              --exec.ip;
            }
          }
          else
          {
            int new_frame_idx = exec.frames_count;
            ref var new_frame = ref exec.PushFrame();
            new_frame.args_info = new FuncArgsInfo(args_bits);
            ptr.InitFrame(exec, ref frame, ref new_frame);
            CallFrame(exec, ref new_frame, new_frame_idx);
          }

          ptr.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallVarMethodNative:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallVarMethodNative(VM vm, ExecState exec, ref Region region, ref Frame frame,
          byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int args_num = (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK);
          int self_idx = exec.stack.sp - args_num - 1;
          ref var self = ref exec.stack.vals[self_idx];

          var class_type = (ClassSymbol)self.type;
          var func_symb = (FuncSymbolNative)class_type._all_members[func_idx];

          exec.self_val_idx = frame.locals_offset + local_idx; //passing ctx idx
          exec.self_val_vals = frame.locals;
          if(CallNative(exec, func_symb, args_bits))
          {
            //let's cancel ip incrementing
            --exec.ip;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.CallGVarMethodNative:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeCallGVarMethodNative(VM vm, ExecState exec, ref Region region, ref Frame frame,
          byte* bytes)
#endif
        {
          int gvar_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          int func_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);
          uint args_bits = Bytecode.Decode32(bytes, ref exec.ip);

          int args_num = (int)(args_bits & FuncArgsInfo.ARGS_NUM_MASK);
          int self_idx = exec.stack.sp - args_num - 1;
          ref var self = ref exec.stack.vals[self_idx];

          var class_type = (ClassSymbol)self.type;
          var func_symb = (FuncSymbolNative)class_type._all_members[func_idx];

          exec.self_val_idx = gvar_idx;
          exec.self_val_vals = frame.module.gvars;
          if(CallNative(exec, func_symb, args_bits))
          {
            //let's cancel ip incrementing
            --exec.ip;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetFuncLocalPtr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetFuncLocalPtr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int func_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          var func_symb = frame.module.decl.func_index.index[func_idx];

          var ptr = FuncPtr.New(vm);
          ptr.Init(frame.module, func_symb._ip_addr);
          exec.stack.Push(Val.NewObj(ptr, func_symb.signature));
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetFuncPtr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetFuncPtr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int imported_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var func = ref frame.module._imported_funcs[imported_idx];
          if(func.symb == null)
            throw frame.module.MakeNotLinkedError(imported_idx);

          var ptr = FuncPtr.New(vm);
          ptr.Init(func.module, func.symb._ip_addr);
          exec.stack.Push(Val.NewObj(ptr, func.symb.signature));
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetFuncNativePtr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetFuncNativePtr(VM vm, ExecState exec, ref Region region, ref Frame frame,
          byte* bytes)
#endif
        {
          int native_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          var nfunc_symb = frame.module._natives[native_idx];

          var ptr = FuncPtr.New(vm);
          ptr.Init(nfunc_symb);
          exec.stack.Push(Val.NewObj(ptr, nfunc_symb.signature));
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetFuncIpPtr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetFuncIpPtr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int func_ip = (int)Bytecode.Decode24(bytes, ref exec.ip);

          var ptr = FuncPtr.New(vm);
          ptr.Init(frame.module, func_ip);
          exec.stack.Push(Val.NewObj(ptr, Types.FuncPtr));
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var obj = ref exec.stack.Peek();
          var class_symb = (ClassSymbol)obj.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          var res = new Val();
          field_symb.getter(exec, obj, ref res, field_symb);
          //NOTE: the getter gives a value we own
          obj._refc?.Release();
          //let's replace the value on the stack
          obj = res;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          exec.stack.Pop(out var obj);
          ref var val = ref exec.stack.vals[--exec.stack.sp];
          var val_refc = val._refc;

          var class_symb = (ClassSymbol)obj.type;
          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.setter(exec, ref obj, val, field_symb);

          val_refc?.Release();
          val._refc = null;
          val.obj = null;
          obj._refc?.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetVarAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetVarAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          //NOTE: the getter gives a value we own, right into its stack slot
          ref var res = ref exec.stack.Push();
          res = default;

          ref var obj = ref frame.locals.vals[frame.locals_offset + local_idx];
          var class_symb = (ClassSymbol)obj.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.getter(exec, obj, ref res, field_symb);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetVarAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetVarAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var val = ref exec.stack.vals[--exec.stack.sp];
          //NOTE: taken now, a setter is free to use the stack
          var val_refc = val._refc;

          ref var obj = ref frame.locals.vals[frame.locals_offset + local_idx];
          var class_symb = (ClassSymbol)obj.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.setter(exec, ref obj, val, field_symb);

          val_refc?.Release();
          val._refc = null;
          val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetAttrPeek:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetAttrPeek(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var val = ref exec.stack.vals[--exec.stack.sp];
          //NOTE: taken now, a setter is free to use the stack
          var val_refc = val._refc;
          ref var obj = ref exec.stack.Peek();

          var class_symb = (ClassSymbol)obj.type;
          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.setter(exec, ref obj, val, field_symb);

          val_refc?.Release();
          val._refc = null;
          val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetRefAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetRefAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          //NOTE: the getter gives a value we own, right into its stack slot
          ref var res = ref exec.stack.Push();
          res = default;

          ref var val_ref_holder = ref frame.locals.vals[frame.locals_offset + local_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          ref var obj = ref val_ref.val;
          var class_symb = (ClassSymbol)obj.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.getter(exec, obj, ref res, field_symb);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetRefAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetRefAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var val = ref exec.stack.vals[--exec.stack.sp];
          //NOTE: taken now, a setter is free to use the stack
          var val_refc = val._refc;

          ref var val_ref_holder = ref frame.locals.vals[frame.locals_offset + local_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          ref var obj = ref val_ref.val;
          var class_symb = (ClassSymbol)obj.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.setter(exec, ref obj, val, field_symb);

          val_refc?.Release();
          val._refc = null;
          val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetGVarAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetGVarAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int gvar_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var val_ref_holder = ref frame.module.gvars.vals[gvar_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          var class_symb = (ClassSymbol)val_ref.val.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          //NOTE: the getter gives a value we own, right into its stack slot
          ref var res = ref exec.stack.Push();
          res = default;
          field_symb.getter(exec, val_ref.val, ref res, field_symb);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetGVarAttr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetGVarAttr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int gvar_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          int fld_idx = (int)Bytecode.Decode16(bytes, ref exec.ip);

          ref var val = ref exec.stack.vals[--exec.stack.sp];
          //NOTE: taken now, a setter is free to use the stack
          var val_refc = val._refc;

          ref var val_ref_holder = ref frame.module.gvars.vals[gvar_idx];
          var val_ref = (ValRef)val_ref_holder._refc;
          var class_symb = (ClassSymbol)val_ref.val.type;

          var field_symb = (FieldSymbol)class_symb._all_members[fld_idx];
          field_symb.setter(exec, ref val_ref.val, val, field_symb);

          val_refc?.Release();
          val._refc = null;
          val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.UnaryNot:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeUnaryNot(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val val = ref stack.vals[stack.sp - 1];
          //resulting operand is Bool as well, so we don't replace it
          val.num = val.num != 1 ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.UnaryNeg:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeUnaryNeg(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val val = ref stack.vals[stack.sp - 1];
          //resulting operand is Int as well, so we don't replace it
          val.num *= -1;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.And:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeAnd(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Bool as well, so we don't replace it
          l_operand.num = l_operand.num == 1 && r_operand.num == 1 ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Or:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeOr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Bool as well, so we don't replace it
          l_operand.num = l_operand.num == 1 || r_operand.num == 1 ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Mod:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeMod(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Int as well, so we don't replace it
          l_operand.num %= r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.BitOr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeBitOr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Int as well, so we don't replace it
          l_operand.num = (long)l_operand.num | (long)r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.BitAnd:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeBitAnd(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Int as well, so we don't replace it
          l_operand.num = (long)l_operand.num & (long)r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.EqualScalar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeEqualScalar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          l_operand.type = Types.Bool;
          l_operand.num = r_operand.num == l_operand.num ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.EqualString:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeEqualString(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          l_operand.type = Types.Bool;
          l_operand.num = (string)r_operand.obj == (string)l_operand.obj ? 1 : 0;
          l_operand.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Equal:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeEqual(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          var res = new Val { type = Types.Bool, num = l_operand.IsDataEqual(ref r_operand) ? 1 : 0 };
          if(r_operand._refc != null)
          {
            r_operand._refc.Release();
            r_operand._refc = null;
          }

          r_operand.obj = null;

          l_operand._refc?.Release();
          l_operand = res;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.LT:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeLT(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //TODO: do we really need to set type for scalar values?
          l_operand.type = Types.Bool;
          l_operand.num = l_operand.num < r_operand.num ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.LTE:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeLTE(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //TODO: do we really need to set type for scalar values?
          l_operand.type = Types.Bool;
          l_operand.num = l_operand.num <= r_operand.num ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GT:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGT(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //TODO: do we really need to set type for scalar values?
          l_operand.type = Types.Bool;
          l_operand.num = l_operand.num > r_operand.num ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GTE:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGTE(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //TODO: do we really need to set type for scalar values?
          l_operand.type = Types.Bool;
          l_operand.num = l_operand.num >= r_operand.num ? 1 : 0;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.UnaryBitNot:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeUnaryBitNot(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val val = ref stack.vals[stack.sp - 1];
          //resulting operand is Int as well, so we don't replace it
          val.num = ~((long)val.num);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeCast:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeCast(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int cast_type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          bool force_type = Bytecode.Decode8(bytes, ref exec.ip) == 1;

          var cast_type = frame.type_refs[cast_type_idx];

          ref var val = ref exec.stack.Peek();

          Cast(ref val, cast_type, force_type);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeAs:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeAs(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int cast_type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          bool force_type = Bytecode.Decode8(bytes, ref exec.ip) == 1;
          var as_type = frame.type_refs[cast_type_idx];

          ref var val = ref exec.stack.Peek();

          CastOrNull(ref val, as_type, force_type);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeIs:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeIs(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int cast_type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          var as_type = frame.type_refs[cast_type_idx];

          ref var val = ref exec.stack.Peek();
          var refc = val._refc;
          val = Types.Is(val, as_type);
          refc?.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Typeof:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeof(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          var type = frame.type_refs[type_idx];

          exec.stack.Push(Val.NewObj(type, Types.Type));
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeofGeneric:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeofGeneric(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          ref var val = ref exec.stack.Peek();
          var type = Generics.ResolveOwnType(val, frame.type_refs[type_idx]);
          val._refc?.Release();
          val = Val.NewObj(type, Types.Type);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeCastGeneric:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeCastGeneric(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var type = PopOwnType(exec, ref frame, (int)Bytecode.Decode24(bytes, ref exec.ip), out var force_type);
          Cast(ref exec.stack.Peek(), type, force_type);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeAsGeneric:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeAsGeneric(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var type = PopOwnType(exec, ref frame, (int)Bytecode.Decode24(bytes, ref exec.ip), out var force_type);
          CastOrNull(ref exec.stack.Peek(), type, force_type);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.TypeIsGeneric:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeTypeIsGeneric(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var type = PopOwnType(exec, ref frame, (int)Bytecode.Decode24(bytes, ref exec.ip), out _);
          ref var val = ref exec.stack.Peek();
          var refc = val._refc;
          val = Types.Is(val, type);
          refc?.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.DefArg:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeDefArg(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          byte arg_idx = Bytecode.Decode8(bytes, ref exec.ip);
          byte def_arg_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int jump_add = (int)Bytecode.Decode16(bytes, ref exec.ip);
          //if default argument is set we need to insert a slot into the stack
          //where it will be set below
          if(frame.args_info.IsDefaultArgUsed(def_arg_idx))
          {
            int total_args_num = frame.args_info.CountArgs() + frame.args_info.CountUsedDefaultArgs();

            //we need to move only passed arguments and move them in reverse order
            //so that they don't overlap during 'movement'
            for(int i = total_args_num - arg_idx - 1/*except last one*/; i-- > 0;)
            {
              ref var tmp = ref exec.stack.vals[frame.locals_offset + arg_idx + i];
              exec.stack.vals[frame.locals_offset + arg_idx + i + 1] = tmp;
              //need to nullify the refcounted so it's not invoked somehow
              tmp.obj = null;
              tmp._refc = null;
            }
          }
          //...otherwise we need to jump out of default argument calculation code
          else
            exec.ip += jump_add;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Scope:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeScope(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int size = (int)Bytecode.Decode16(bytes, ref exec.ip);

          exec.PushRegion(region.frame_idx, exec.ip + 1, exec.ip + size);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Defer:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeDefer(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int size = (int)Bytecode.Decode16(bytes, ref exec.ip);

          region.defers ??= new DeferSupport();

          ref var d = ref region.defers.Add();
          d.ip = exec.ip + 1;
          d.max_ip = exec.ip + size;

          //NOTE: we need to skip the defer block
          exec.ip += size;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Paral:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeParal(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int size = (int)Bytecode.Decode16(bytes, ref exec.ip);

          var paral = CoroutinePool.New<ParalBlock>(vm);
          paral.Init(exec.ip + 1, exec.ip + size);

          int tmp_ip = exec.ip;
          while(tmp_ip < (exec.ip + size))
          {
            ++tmp_ip;
            FetchBlock(
              ref tmp_ip,
              exec, bytes,
              paral.branches,
              paral.defers,
              out var tmp_size
            );
            tmp_ip += tmp_size;
          }

          //NOTE: since there's a new coroutine we want to skip ip incrementing
          //      which happens below and proceed right to the execution of
          //      the new coroutine
          exec.coroutine = paral;
          //let's cancel ip incrementing
          --exec.ip;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.ParalAll:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeParalAll(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int size = (int)Bytecode.Decode16(bytes, ref exec.ip);

          var paral = CoroutinePool.New<ParalAllBlock>(vm);
          paral.Init(exec.ip + 1, exec.ip + size);

          int tmp_ip = exec.ip;
          while(tmp_ip < (exec.ip + size))
          {
            ++tmp_ip;
            FetchBlock(
              ref tmp_ip,
              exec, bytes,
              paral.branches,
              paral.defers,
              out var tmp_size
            );

            tmp_ip += tmp_size;
          }

          //NOTE: since there's a new coroutine we want to skip ip incrementing
          //      which happens below and proceed right to the execution of
          //      the new coroutine
          exec.coroutine = paral;
          //let's cancel ip incrementing
          --exec.ip;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.New:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeNew(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);
          var type = frame.type_refs[type_idx];

          if(type is not ClassSymbol cls)
            throw new Exception("Not a class symbol: " + type);

          //NOTE: we don't increment refcounted here since the new instance
          //      is not attached to any variable and is expected to have refs == 1
          ref var val = ref exec.stack.Push();
          cls.creator(exec, ref val, cls);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.NewGeneric:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeNewGeneric(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int type_idx = (int)Bytecode.Decode24(bytes, ref exec.ip);

          //NOTE: what knows T is replaced with the new instance
          ref var val = ref exec.stack.Peek();
          var self = val;
          var cls = (ClassSymbol)Generics.ResolveOwnType(self, frame.type_refs[type_idx]);
          val = default;
          cls.creator(exec, ref val, cls);
          self._refc?.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetUpval:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetUpval(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int frame_local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          int func_ptr_local_idx = Bytecode.Decode8(bytes, ref exec.ip);
          var mode = (UpvalMode)Bytecode.Decode8(bytes, ref exec.ip);

          var addr = (FuncPtr)exec.stack.vals[exec.stack.sp - 1].obj;

          ref var upval = ref addr.upvals.Push();
          upval.frame_local_idx = func_ptr_local_idx;

          ref var val = ref frame.locals.vals[frame.locals_offset + frame_local_idx];

          if(val._refc != null)
          {
            //TODO: it's quite a rare case so we use reflection here
            if(mode == UpvalMode.COPY && val._refc is ValRef vr)
              upval.val = vr.val.Clone();
            else
            {
              val._refc.Retain();
              upval.val = val;
            }
          }
          else
            upval.val = val;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Inc:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeInc(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = Bytecode.Decode8(bytes, ref exec.ip);
          ++frame.locals.vals[frame.locals_offset + var_idx].num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.Dec:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeDec(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int var_idx = Bytecode.Decode8(bytes, ref exec.ip);
          --frame.locals.vals[frame.locals_offset + var_idx].num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.ArrIdx:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeArrIdx(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int idx = exec.stack.PopFast();
          ref var arr = ref exec.stack.Peek();

          var class_type = (ArrayTypeSymbol)arr.type;
          var res = class_type.ArrGetAt(arr, idx);

          arr._refc?.Release();
          //let's replace with the result
          arr = res;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.ArrIdxW:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeArrIdxW(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int idx = exec.stack.PopFast();
          exec.stack.Pop(out var arr);
          exec.stack.Pop(out var val);

          var class_type = (ArrayTypeSymbol)arr.type;
          class_type.ArrSetAt(arr, idx, val);

          val._refc?.Release();
          arr._refc?.Release();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.ArrAddInplace:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeArrAddInplace(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          //taking copy not ref since during Pop in binding operator stack will be cleared
          var self = exec.stack.vals[exec.stack.sp - 2];
          self._refc?.Retain();
          var class_type = (ArrayTypeSymbol)self.type;
          //NOTE: Add must be at 0 index
          ((FuncSymbolNative)class_type._all_members[0]).cb(exec, default);
          exec.stack.Push(self);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.BitShr:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeBitShr(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Int as well, so we don't replace it
          l_operand.num = (long)l_operand.num >> (int)r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.BitShl:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeBitShl(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;

          ref Val r_operand = ref stack.vals[--stack.sp];
          ref Val l_operand = ref stack.vals[stack.sp - 1];

          //resulting operand is Int as well, so we don't replace it
          l_operand.num = (long)l_operand.num << (int)r_operand.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.MapIdx:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeMapIdx(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;
          ref var key = ref stack.vals[--stack.sp];
          ref var map = ref stack.vals[stack.sp - 1];

          var class_type = (MapTypeSymbol)map.type;
          //NOTE: the value is ours already
          class_type.MapTryGet(map, key, out var res);

          key._refc?.Release();
          key._refc = null;
          key.obj = null;
          map._refc?.Release();
          //let's replace with the result
          map = res;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.MapIdxW:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeMapIdxW(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          var stack = exec.stack;
          ref var key = ref stack.vals[--stack.sp];
          ref var map = ref stack.vals[--stack.sp];
          ref var val = ref stack.vals[--stack.sp];

          var class_type = (MapTypeSymbol)map.type;
          class_type.MapSet(map, key, val);

          key._refc?.Release();
          key._refc = null;
          key.obj = null;
          val._refc?.Release();
          val._refc = null;
          val.obj = null;
          map._refc?.Release();
          map._refc = null;
          map.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.MapAddInplace:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeMapAddInplace(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          //taking copy not ref since during Pop in binding operator stack will be cleared
          var self = exec.stack.vals[exec.stack.sp - 3];
          self._refc?.Retain();
          var class_type = (MapTypeSymbol)self.type;
          //NOTE: Add must be at 0 index
          ((FuncSymbolNative)class_type._all_members[0]).cb(exec, default);
          exec.stack.Push(self);
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.MakeRef:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeMakeRef(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref var curr = ref frame.locals.vals[frame.locals_offset + local_idx];

          //replacing existing val with ValRef if it's not already a ValRef
          //(this a special case required e.g for loop variables)
          if(curr.type != Types.ValRef ||
             curr._refc == null /*since we don't clear type, let's check for _refc as well*/)
          {
            var vr_val = new Val();
            vr_val.type = Types.ValRef;
            var vr = ValRef.New(vm);
            //NOTE: we wrap an existing value
            vr.val = curr;
            vr_val._refc = vr;
            curr = vr_val;
          }
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetRef:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetRef(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref var val_ref_holder = ref frame.locals.vals[frame.locals_offset + local_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          ref Val v = ref exec.stack.Push();
          v = val_ref.val;
          v._refc?.Retain();
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.SetRef:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeSetRef(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref var new_val = ref exec.stack.vals[--exec.stack.sp];

          ref var val_ref_holder = ref frame.locals.vals[frame.locals_offset + local_idx];
          var val_ref = (ValRef)val_ref_holder._refc;
          val_ref.val._refc?.Release();
          val_ref.val = new_val;
          new_val._refc = null;
          new_val.obj = null;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
          case Opcodes.GetRefScalar:
#else
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe static void OpcodeGetRefScalar(VM vm, ExecState exec, ref Region region, ref Frame frame, byte* bytes)
#endif
        {
          int local_idx = Bytecode.Decode8(bytes, ref exec.ip);

          ref var val_ref_holder = ref frame.locals.vals[frame.locals_offset + local_idx];
          var val_ref = (ValRef)val_ref_holder._refc;

          ref Val v = ref exec.stack.Push();
          v.type = val_ref.val.type;
          v.num = val_ref.val.num;
        }
#if BHL_USE_OPCODE_SWITCH
          break;
#endif

#if BHL_USE_OPCODE_SWITCH
        }

        ++ip;
      }
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void ExitFrame(ExecState exec, ref Frame frame)
    {
      for(int i = exec.regions_count; i-- > frame.region_offset_idx;)
      {
        ref var tmp_region = ref exec.regions[i];
        if(tmp_region.defers != null && tmp_region.defers.count > 0)
          tmp_region.defers.ExitScope(exec);
      }
      exec.regions_count = frame.region_offset_idx;
      frame.ReleaseLocals();
      if(frame.return_vars_num > 0)
        frame.ReturnVars(exec.stack);
      exec.stack.sp = frame.locals_offset + frame.return_vars_num;
      --exec.frames_count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static unsafe void FetchBlock(
      ref int ip,
      ExecState exec,
      byte* bytes,
      List<Coroutine> branches,
      VM.DeferSupport defers,
      out int size
    )
    {
      var type = (Opcodes)bytes[ip];
      size = (int)Bytecode.Decode16(bytes, ref ip);

      if(type == Opcodes.Scope)
      {
        var br = CoroutinePool.New<ParalBranchBlock>(exec.vm);
        br.Init(exec, ip + 1, ip + size);
        branches.Add(br);
      }
      else if(type == Opcodes.Paral)
      {
        var paral = CoroutinePool.New<ParalBlock>(exec.vm);
        paral.Init(ip + 1, ip + size);
        branches.Add(paral);
      }
      else if(type == Opcodes.ParalAll)
      {
        var paral = CoroutinePool.New<ParalAllBlock>(exec.vm);
        paral.Init(ip + 1, ip + size);
        branches.Add(paral);
      }
      else if(type == Opcodes.Defer)
      {
        ref var d = ref defers.Add();
        d.ip = ip + 1;
        d.max_ip = ip + size;
      }
      else
        throw new Exception("Not supported block type: " + type);
    }
  }
}

}
