using System.Buffers;
using System.Collections.Generic;
using System.IO;

namespace bhl.marshall
{

public class MsgPackDataWriter : IWriter
{
  Stream stream;
  bhl.MsgPack.MsgPackWriter io;
  //NOTE: fields left to write, or for a container of unspecified size -1 - (fields written so far)
  Stack<int> space = new Stack<int>();
  Stack<long> unspecified_pos = new Stack<long>();

  public Stream Stream => stream;

  public MsgPackDataWriter(Stream stream)
  {
    Reset(stream);
  }

  public void Reset(Stream stream)
  {
    this.stream = stream;
    io = new bhl.MsgPack.MsgPackWriter(stream);
    space.Clear();
    unspecified_pos.Clear();
    //the top level is not a container, anything can follow
    space.Push(-1);
  }

  void DecSpace()
  {
    if(space.Count == 0)
      throw new Error(ErrorCode.NO_RESERVED_SPACE);

    int left = space.Pop();
    if(left == 0)
      throw new Error(ErrorCode.NO_RESERVED_SPACE);

    space.Push(left - 1);
  }

  public void BeginContainer(int size)
  {
    DecSpace();
    space.Push(size);
    if(size == -1)
    {
      //NOTE: the amount of fields is patched in once it's known, so a reader can skip the ones
      //      it doesn't know about
      unspecified_pos.Push(stream.Position);
      stream.WriteByte(0xdc);
      stream.WriteByte(0);
      stream.WriteByte(0);
    }
    else
      io.WriteArrayHeader(size);
  }

  public void EndContainer()
  {
    if(space.Count <= 1)
      throw new Error(ErrorCode.NO_RESERVED_SPACE);

    int left = space.Pop();
    if(left < 0)
    {
      int fields = -1 - left;
      if(fields > ushort.MaxValue)
        throw new Error(ErrorCode.NO_RESERVED_SPACE, "Too many fields: " + fields);
      long end = stream.Position;
      stream.Position = unspecified_pos.Pop() + 1;
      stream.WriteByte((byte)(fields >> 8));
      stream.WriteByte((byte)fields);
      stream.Position = end;
      return;
    }
    if(left != 0)
      throw new Error(ErrorCode.DANGLING_DATA, "Not written items amount: " + left);
  }

  public void WriteRaw(byte[] v, int len)
  {
    io.WriteRawHeader(len);
    stream.Write(v, 0, len);
    DecSpace();
  }

  public void WriteI8(sbyte v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteU8(byte v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteI16(short v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteU16(ushort v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteI32(int v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteU32(uint v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteU64(ulong v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteI64(long v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteBool(bool v)
  {
    io.Write(v ? 1 : 0);
    DecSpace();
  }

  public void WriteFloat(float v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteDouble(double v)
  {
    io.Write(v);
    DecSpace();
  }

  public void WriteString(string v)
  {
    if(v == null)
      io.Write("");
    else
      io.Write(v);
    DecSpace();
  }

  public void WriteNil()
  {
    io.WriteNil();
    DecSpace();
  }
}

public class MsgPackDataReader : IReader
{
  Stream stream;
  bhl.MsgPack.MsgPackReader io;

  public Stream Stream => stream;

  struct StructPos
  {
    public int max;
    public int curr;
    //set for a container the data doesn't have at all
    public bool missing;
    public long jump_back_pos;

    public StructPos(int max)
    {
      this.max = max;
      curr = 0;
      missing = false;
      jump_back_pos = 0;
    }
  }

  bool raw_pending;

  Stack<StructPos> structs_pos = new Stack<StructPos>();

  public MsgPackDataReader(Stream _stream)
  {
    Reset(_stream);
  }

  public void Reset(Stream _stream)
  {
    stream = _stream;
    structs_pos.Clear();
    io = new bhl.MsgPack.MsgPackReader(stream);
  }

  public void SetPos(long pos)
  {
    stream.Position = pos;
    structs_pos.Clear();
  }

  //NOTE: data written before a field existed simply has fewer fields, such a field keeps the
  //      value it had
  bool AtContainerEnd()
  {
    if(structs_pos.Count == 0)
      return false;
    var ap = structs_pos.Peek();
    return ap.curr >= ap.max;
  }

  bool Next()
  {
    if(AtContainerEnd())
      return false;

    if(!io.Read())
      throw new Error(ErrorCode.IO_READ);

    MoveSpaceCursor();
    return true;
  }

  //NOTE: reads elsewhere in the stream, which must not count as fields of the container being read
  public void BeginJump(long pos)
  {
    structs_pos.Push(new StructPos(int.MaxValue) { jump_back_pos = stream.Position });
    stream.Position = pos;
  }

  public void EndJump()
  {
    stream.Position = structs_pos.Pop().jump_back_pos;
  }

  int NextInt(int v)
  {
    if(!Next())
      return v;

    if(io.IsSigned())
      return io.ValueSigned;
    else if(io.IsUnsigned())
      return (int)io.ValueUnsigned;
    else
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);
  }

  bool NextBool(bool v)
  {
    if(!Next())
      return v;

    if(io.IsUnsigned())
      return io.ValueUnsigned != 0;
    else if(io.IsSigned())
      return (uint)io.ValueSigned != 0;
    else if(io.IsBoolean())
      return (bool)io.ValueBoolean;
    else
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);
  }

  long NextLong(long v)
  {
    if(!Next())
      return v;

    if(io.IsUnsigned())
      return (long)io.ValueUnsigned;
    else if(io.IsSigned())
      return io.ValueSigned;
    else if(io.IsUnsigned64())
      return (long)io.ValueUnsigned64;
    else if(io.IsSigned64())
      return io.ValueSigned64;
    else
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);
  }

  public void ReadI8(ref sbyte v)
  {
    v = (sbyte)NextInt(v);
  }

  public void ReadI16(ref short v)
  {
    v = (short)NextInt(v);
  }

  public void ReadI32(ref int v)
  {
    v = NextInt(v);
  }

  public void ReadU8(ref byte v)
  {
    v = (byte)NextInt(v);
  }

  public void ReadU16(ref ushort v)
  {
    v = (ushort)NextInt(v);
  }

  public void ReadU32(ref uint v)
  {
    v = (uint)NextInt((int)v);
  }

  public void ReadU64(ref ulong v)
  {
    v = (ulong)NextLong((long)v);
  }

  public void ReadI64(ref long v)
  {
    v = NextLong(v);
  }

  public void ReadBool(ref bool v)
  {
    v = NextBool(v);
  }

  public void ReadFloat(ref float v)
  {
    if(!Next())
      return;

    if(io.IsUnsigned())
    {
      v = io.ValueUnsigned;
    }
    else if(io.IsSigned())
    {
      v = io.ValueSigned;
    }
    else
    {
      switch(io.Type)
      {
        case bhl.MsgPack.TypePrefixes.Float:
          v = io.ValueFloat;
          break;
        case bhl.MsgPack.TypePrefixes.Double:
          var tmp = io.ValueDouble;
          //TODO:
          //if(tmp > float.MaxValue || tmp < float.MinValue)
          //{
          //  return ErrorCode.TYPE_DONT_MATCH; 
          //}
          v = (float) tmp;
          break;
        default:
          throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);
      }
    }
  }

  public void ReadDouble(ref double v)
  {
    if(!Next())
      return;

    if(io.IsUnsigned())
    {
      v = io.ValueUnsigned;
    }
    else if(io.IsSigned())
    {
      v = io.ValueSigned;
    }
    else
    {
      switch(io.Type)
      {
        case bhl.MsgPack.TypePrefixes.Float:
          v = (double)io.ValueFloat;
          break;
        case bhl.MsgPack.TypePrefixes.Double:
          v = io.ValueDouble;
          break;
        case bhl.MsgPack.TypePrefixes.UInt64:
          v = (double)io.ValueUnsigned64;
          break;
        case bhl.MsgPack.TypePrefixes.Int64:
          v = (double)io.ValueSigned64;
          break;
        default:
          throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);
      }
    }
  }

  public void ReadRawBegin(ref int vlen)
  {
    raw_pending = Next();
    if(!raw_pending)
      return;

    if(!io.IsRaw())
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);

    vlen = (int)io.Length;
  }

  public void ReadRawEnd(byte[] v)
  {
    if(!raw_pending)
      return;
    raw_pending = false;

    if(!io.IsRaw())
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);

    io.ReadValueRaw(v, 0, (int)io.Length);
  }

  public void ReadString(ref string v)
  {
    if(!Next())
      return;

    if(!io.IsRaw())
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);

    var strbuf = ArrayPool<byte>.Shared.Rent((int)io.Length);
    io.ReadValueRaw(strbuf, 0, (int)io.Length);
    v = System.Text.Encoding.UTF8.GetString(strbuf, 0, (int)io.Length);
    ArrayPool<byte>.Shared.Return(strbuf);
  }

  public int BeginContainer()
  {
    if(AtContainerEnd())
    {
      structs_pos.Push(new StructPos(0) { missing = true });
      return 0;
    }

    if(!io.Read())
      throw new Error(ErrorCode.IO_READ);

    if(!io.IsArray())
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);

    int len = (int)io.Length;
    structs_pos.Push(new StructPos(len));
    return len;
  }

  public void GetArraySize(ref int v)
  {
    if(!io.IsArray())
      throw new Error(ErrorCode.TYPE_MISMATCH, "Got type: " + io.Type);

    v = (int)io.Length;
  }

  void SkipField()
  {
    if(!io.Read())
      return;

    if(!io.IsArray() && !io.IsMap())
    {
      //NOTE: if value is raw we need to read all of its data
      if(io.IsRaw())
      {
        var buf = ArrayPool<byte>.Shared.Rent((int)io.Length);
        io.ReadValueRaw(buf, 0, (int)io.Length);
        ArrayPool<byte>.Shared.Return(buf);
      }

      return;
    }

    uint array_len = io.Length;
    for(uint i = 0; i < array_len; ++i)
      SkipField();
  }

  public void EndContainer()
  {
    //fields written by a newer version
    while(!AtContainerEnd())
    {
      SkipField();
      MoveSpaceCursor();
    }

    if(!structs_pos.Pop().missing)
      MoveSpaceCursor();
  }

  void MoveSpaceCursor()
  {
    if(structs_pos.Count > 0)
    {
      var ap = structs_pos.Pop();
      ap.curr++;
      //for debug
      //Console.WriteLine(new String('>', structs_pos.Count) + " CURSOR " + ap.curr + " /" + ap.max + " level: " + structs_pos.Count);
      structs_pos.Push(ap);
    }
  }
}

}