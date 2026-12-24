using BenchmarkDotNet.Attributes;
using bhl;

//What it costs a cold stack to take Depth frames of LOCALS slots each, the way a Frame opcode
//reserves them. A stack that was there before is past this: fibers and their stacks are pooled
public class BenchStackReserve
{
  const int LOCALS = 4;

  [Params(16, 500)]
  public int Depth;

  [Benchmark]
  public int ColdFrames()
  {
    var stack = new ValStack(32);
    for(int i = 0; i < Depth; ++i)
    {
      stack.Reserve(LOCALS);
      stack.sp += LOCALS;
    }
    return stack.vals.Length;
  }
}
