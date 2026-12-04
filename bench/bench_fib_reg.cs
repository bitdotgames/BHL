using System;
using System.Runtime.InteropServices;
using bhl;

//Spike: a register VM that can run fib and nothing else. The bytecode is hand assembled,
//the compiler knows nothing about it. It keeps what the real VM pays for per opcode
//(Val slots, function pointer dispatch, ip and base in memory, per-op loop checks, type writes)
//so that the difference against FibonacciBHL is the instruction encoding alone.
public unsafe class RegFibSpike
{
  enum Op : byte { Frame, JmpNeI, RetI, SubI, Call, Add, Ret, MAX }

  struct Frame
  {
    public int return_ip;
    public int caller_base;
    public int min_ip;
    public int max_ip;
  }

  static readonly delegate*<RegFibSpike, byte*, void>[] handlers = new delegate*<RegFibSpike, byte*, void>[(int)Op.MAX];

  static readonly byte[] fib_code = {
    /* 0*/ (byte)Op.Frame, 3,
    /* 2*/ (byte)Op.JmpNeI, 0, 0, 9, 0,   //if r0 != 0 goto 9
    /* 7*/ (byte)Op.RetI, 0,
    /* 9*/ (byte)Op.JmpNeI, 0, 1, 16, 0,  //if r0 != 1 goto 16
    /*14*/ (byte)Op.RetI, 1,
    /*16*/ (byte)Op.SubI, 1, 0, 1,        //r1 = r0 - 1
    /*20*/ (byte)Op.Call, 1, 0, 0,        //r1 = fib(r1)
    /*24*/ (byte)Op.SubI, 2, 0, 2,        //r2 = r0 - 2
    /*28*/ (byte)Op.Call, 2, 0, 0,        //r2 = fib(r2)
    /*32*/ (byte)Op.Add, 1, 1, 2,         //r1 = r1 + r2
    /*36*/ (byte)Op.Ret, 1,
  };

  byte* code;
  Val[] regs = new Val[256];
  Frame[] frames = new Frame[64];
  int frames_count;
  int ip;
  int base_idx;
  BHS status;
  object coroutine;

  static RegFibSpike()
  {
    handlers[(int)Op.JmpNeI] = &OpJmpNeI;
    handlers[(int)Op.RetI] = &OpRetI;
    handlers[(int)Op.SubI] = &OpSubI;
    handlers[(int)Op.Call] = &OpCall;
    handlers[(int)Op.Add] = &OpAdd;
    handlers[(int)Op.Ret] = &OpRet;
  }

  public RegFibSpike()
  {
    code = (byte*)NativeMemory.Alloc((nuint)fib_code.Length);
    Marshal.Copy(fib_code, 0, (IntPtr)code, fib_code.Length);
  }

  public int Execute(int n)
  {
    base_idx = 0;
    regs[0].type = Types.Int;
    regs[0].num = n;

    frames_count = 0;
    PushFrame(-1, 0);
    ip = 2;

    status = BHS.SUCCESS;
    while(frames_count > 0 && status == BHS.SUCCESS)
    {
      ref var frame = ref frames[frames_count - 1];
      if(coroutine != null)
        throw new Exception("Not supported");
      else if(ip < frame.min_ip || ip > frame.max_ip)
        throw new Exception("Out of region");
      else
      {
        handlers[code[ip]](this, code);
        ++ip;
      }
    }
    return (int)regs[0].num;
  }

  void PushFrame(int return_ip, int caller_base)
  {
    if(frames_count == frames.Length)
      Array.Resize(ref frames, frames_count << 1);
    ref var frame = ref frames[frames_count++];
    frame.return_ip = return_ip;
    frame.caller_base = caller_base;
    frame.min_ip = 0;
    frame.max_ip = fib_code.Length - 1;
  }

  void PopFrame()
  {
    ref var frame = ref frames[--frames_count];
    base_idx = frame.caller_base;
    ip = frame.return_ip;
  }

  static void OpJmpNeI(RegFibSpike vm, byte* code)
  {
    int a = code[++vm.ip];
    int imm = code[++vm.ip];
    int target = code[vm.ip + 1] | code[vm.ip + 2] << 8;
    vm.ip += 2;
    if(vm.regs[vm.base_idx + a].num != imm)
      vm.ip = target - 1;
  }

  static void OpRetI(RegFibSpike vm, byte* code)
  {
    int imm = code[++vm.ip];
    ref var dst = ref vm.regs[vm.base_idx];
    dst.type = Types.Int;
    dst.num = imm;
    vm.PopFrame();
  }

  static void OpRet(RegFibSpike vm, byte* code)
  {
    int a = code[++vm.ip];
    ref var dst = ref vm.regs[vm.base_idx];
    ref var src = ref vm.regs[vm.base_idx + a];
    dst.type = src.type;
    dst.num = src.num;
    vm.PopFrame();
  }

  static void OpSubI(RegFibSpike vm, byte* code)
  {
    int d = code[++vm.ip];
    int a = code[++vm.ip];
    int imm = code[++vm.ip];
    ref var dst = ref vm.regs[vm.base_idx + d];
    dst.type = Types.Int;
    dst.num = vm.regs[vm.base_idx + a].num - imm;
  }

  static void OpAdd(RegFibSpike vm, byte* code)
  {
    int d = code[++vm.ip];
    int a = code[++vm.ip];
    int b = code[++vm.ip];
    ref var dst = ref vm.regs[vm.base_idx + d];
    dst.type = Types.Int;
    dst.num = vm.regs[vm.base_idx + a].num + vm.regs[vm.base_idx + b].num;
  }

  static void OpCall(RegFibSpike vm, byte* code)
  {
    int arg = code[++vm.ip];
    int func_ip = code[vm.ip + 1] | code[vm.ip + 2] << 8;
    vm.ip += 2;

    vm.PushFrame(vm.ip, vm.base_idx);
    vm.base_idx += arg;

    int frame_size = code[func_ip + 1];
    if(vm.base_idx + frame_size > vm.regs.Length)
      Array.Resize(ref vm.regs, vm.regs.Length << 1);

    //the loop's ++ip lands on the first opcode after Frame
    vm.ip = func_ip + 1;
  }
}
