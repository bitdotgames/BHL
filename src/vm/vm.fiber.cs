#define BHL_STACKTRACE
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace bhl
{

public partial class VM : INamedResolver
{
  public class Fiber : ITask
  {
    public readonly VM vm;

    internal FuncAddr func_addr;
    public FuncAddr FuncAddr => func_addr;

    internal FiberRef parent;
    public FiberRef Parent => parent;

    internal readonly List<FiberRef> children = new List<FiberRef>();
    public IReadOnlyList<FiberRef> Children => children;

    //NOTE: -1 means it's in released state,
    //      public only for inspection
    public int refs;

    internal int id;
    public int Id => id;

    internal bool stop_guard;

    public readonly ExecState exec = new ExecState();

    public ValStack Stack => exec.stack;

    public BHS status => exec.status;

    static public Fiber New(VM vm)
    {
      Fiber fb;
      if(vm.fibers_pool.stack.Count == 0)
      {
        ++vm.fibers_pool.miss;
        fb = new Fiber(vm);
      }
      else
      {
        ++vm.fibers_pool.hits;
        fb = vm.fibers_pool.stack.Pop();

        if(fb.refs != -1)
          throw new Exception("Expected to be released, refs " + fb.refs);
      }

      fb.refs = 1;
      fb.stop_guard = false;
      fb.parent.Clear();
      fb.children.Clear();

      return fb;
    }

    static void Del(Fiber fb)
    {
      if(fb.refs != 0)
        throw new Exception("Freeing invalid object, refs " + fb.refs);

      fb.refs = -1;

      if(fb.status == BHS.FAILURE)
        fb.exec.Abort();
      else
        fb.exec.ExitFrames();
      fb.vm.fibers_pool.stack.Push(fb);
    }

    //NOTE: use New() instead
    Fiber(VM vm)
    {
      this.vm = vm;
      exec.vm = vm;
      exec.fiber = this;
    }

    void _AfterStop()
    {
      if(IsStopped())
        return;
      stop_guard = true;

      //NOTE: frames may already be cleaned up by OpcodeReturn for naturally completed fibers
      if(exec.frames_count > 0)
        exec.ExitFrames();

      //NOTE: we assign Fiber ip to a special value which is just one value after STOP_IP
      //      this way Fiber breaks its current Frame execution loop.
      exec.ip = STOP_IP + 1;

      if(status == BHS.FAILURE)
        exec.stack.ClearAndRelease();
    }

    internal void AddChild(Fiber fb)
    {
      fb.parent.Set(this);
      children.Add(new FiberRef(fb));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Retain()
    {
      if(refs == -1)
        throw new Exception("Invalid state(-1)");
      ++refs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Release()
    {
      if(refs == -1)
        throw new Exception("Invalid state(-1)");
      if(refs == 0)
        throw new Exception("Double free(0)");

      --refs;
      if(refs == 0)
        Del(this);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsStopped()
    {
      return stop_guard || exec.ip >= STOP_IP;
    }

    public void GetStackTrace(List<VM.TraceItem> trace)
    {
      exec.GetStackTrace(trace);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool ITask.Tick()
    {
      return Tick();
    }

    //Returns true if we are still running
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Tick()
    {
      if(IsStopped())
        return false;

#if BHL_STACKTRACE
      try
#endif
      {
        exec.Execute();

        //Checking if there's no running coroutine
        if(status != BHS.RUNNING)
          _AfterStop();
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
        //NOTE: it can't go on, but its frames stay until it's released: a host may ask for a stack trace
        stop_guard = true;
        exec.status = BHS.FAILURE;
        throw new Error(trace, e);
      }
#endif

      return !IsStopped();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ITask.Stop()
    {
      Stop();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ITask.Release()
    {
      Release();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Stop(bool with_children = false)
    {
      if(!IsStopped())
      {
#if BHL_STACKTRACE
        try
#endif
        {
          _AfterStop();
          exec.stack.ClearAndRelease();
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

          throw new Error(trace, e);
        }
#endif
      }

      if(with_children)
        StopChildren();
    }

    //NOTE: we don't release children, since we don't own them
    //      (either VM owns them and will Release them since they are stopped,
    //       or it will be user's responsibility)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StopChildren()
    {
      foreach(var child_ref in children)
      {
        var child = child_ref.Get();
        child?.Stop(with_children: true);
      }
    }
  }

  public struct FiberRef
  {
    int id;
    Fiber fiber;

    public bool IsRunning  => !(Get()?.IsStopped() ?? true);

    public FiberRef(Fiber fiber)
    {
      this.id = (fiber?.id ?? 0);
      this.fiber = fiber;
    }

    public FiberRef(Val val)
    {
      this.id = (int)val.num;
      this.fiber = (VM.Fiber)val.obj;
    }

    public static Val AsVal(VM.Fiber fb)
    {
      var val = Val.NewObj(fb, Types.FiberRef);
      //let's encode FiberRef into Val
      val.num = fb.id;
      return val;
    }

    public Fiber Get()
    {
      return (fiber?.id ?? 0) == id ? fiber : null;
    }

    public void Set(Fiber fiber)
    {
      this.id = (fiber?.id ?? 0);
      this.fiber = fiber;
    }

    public void Clear()
    {
      this.fiber = null;
    }
  }


  int fibers_ids = 0;
  List<Fiber> fibers = new List<Fiber>();
  public IReadOnlyList<Fiber> Fibers => fibers;
  public Fiber last_fiber = null;

  [Flags]
  public enum FiberOptions
  {
    Detach = 1,
  }

  public Fiber Start(FuncAddr addr)
  {
    return Start(addr, new FuncArgsInfo(0u), new StackList<Val>());
  }

  public Fiber Start(FuncAddr addr, FuncArgsInfo args_info, StackList<Val> args, FiberOptions opts = 0)
  {
    var fb = Fiber.New(this);
    fb.func_addr = addr;
    Register(fb, null, opts);

    int frame_idx = fb.exec.frames_count;
    ref var frame = ref fb.exec.PushFrame();
    frame.args_info = args_info;

    //checking native call
    if(addr.fsn != null)
    {
      //let's exit immediately
      frame.start_ip = VM.EXIT_FRAME_IP;
      fb.exec.PushFrameRegion(addr.fsn, ref frame, frame_idx, args);
    }
    else
    {
      frame.InitWithModule(addr.module ?? modules_by_id[addr.fs._module.id], addr.ip);
      fb.exec.PushFrameRegion(ref frame, frame_idx, args);
    }

    return fb;
  }

  public Fiber Start(
    VM.ExecState origin_exec,
    FuncPtr ptr,
    ref Frame origin_frame,
    StackList<Val> args,
    FiberOptions opts = 0
    )
  {
    var new_fiber = Fiber.New(this);
    new_fiber.func_addr = ptr.func_addr;
    Register(new_fiber, origin_exec.fiber, opts);

    int new_frame_idx = new_fiber.exec.frames_count;
    ref var new_frame = ref new_fiber.exec.PushFrame();
    new_frame.args_info = new FuncArgsInfo(args.Count);
    ptr.InitFrame(new_fiber.exec, ref origin_frame, ref new_frame);

    if(ptr.native != null)
      new_fiber.exec.PushFrameRegion(ptr.native, ref new_frame, new_frame_idx, args);
    else
      new_fiber.exec.PushFrameRegion(ref new_frame, new_frame_idx, args);

    return new_fiber;
  }

  public Fiber Start(
    VM.ExecState origin_exec,
    FuncPtr ptr,
    StackList<Val> args,
    FiberOptions opts = 0
  )
  {
    ref var origin_frame = ref origin_exec.frames[origin_exec.frames_count - 1];
    return Start(origin_exec, ptr, ref origin_frame, args, opts);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  void Register(Fiber fb, Fiber parent, FiberOptions opts)
  {
    fb.id = ++fibers_ids;
    fb.exec.status = BHS.NONE;
    //NOTE: a bitwise test, not HasFlag - that one boxes both operands, which measured as
    //      48 bytes per fiber start
    if((opts & FiberOptions.Detach) == 0)
    {
      fibers.Add(fb);
      parent?.AddChild(fb);
    }
  }
}

}
