using System;
using System.IO;
using System.Collections.Generic;
using System.Buffers;

namespace bhl
{

public enum ModuleBinaryFormat
{
  FMT_BIN         = 0,
  FMT_LZ4         = 1,
  //NOTE: same idea as FMT_LZ4, but modules are grouped into chunks and each
  //      chunk is LZ4-compressed as a whole (rather than each module on its
  //      own) - compressing many small modules together achieves better
  //      compaction than compressing each one individually
  FMT_LZ4_CHUNKED = 2,
}

public interface IModuleLoader
{
  ModuleDeclared Load(string module_name, INamedResolver resolver);
}

public class ModuleLoader : IModuleLoader
{
  public const byte CODEC_RAW = 0;
  public const byte CODEC_LZ4 = 1;

  //NOTE: a stored run of bytes which holds one module or several of them packed together
  public class Blob
  {
    //from the end of the file header
    public long offset;
    public int stored_len;
    public byte codec;
    public int unpacked_len;
    public int modules_num;
    //NOTE: unpacked bytes of a blob shared by several modules, so it's unpacked only once
    internal byte[] unpacked;
  }

  public class Entry
  {
    public int blob;
    public int offset;
    public int len;
  }

  Types types;
  Stream source;
  long data_pos;
  Lz4DecoderStream decoder = new Lz4DecoderStream();
  MemoryStream module_stream = new MemoryStream();
  MemoryStream lz_stream = new MemoryStream();

  List<Blob> blobs = new List<Blob>();
  public IReadOnlyList<Blob> Blobs => blobs;

  Dictionary<string, Entry> name2entry = new Dictionary<string, Entry>();
  public IReadOnlyDictionary<string, Entry> Entries => name2entry;

  List<(string name, string version)> required_bindings = new List<(string name, string version)>();
  public IEnumerable<(string name, string version)> RequiredBindings => required_bindings;

  public ModuleLoader(Types types, Stream source)
  {
    this.types = types;
    Init(source);
  }

  void Init(Stream source_)
  {
    name2entry.Clear();
    blobs.Clear();
    required_bindings.Clear();

    source = source_;
    source.Position = 0;

    var reader = new marshall.MsgPackDataReader(source);

    byte format_version = 0;
    reader.ReadU8(ref format_version);
    if(format_version != ModuleDeclared.FORMAT_VERSION)
      throw new Exception("Unsupported file format version: " + format_version + ", expected: " + ModuleDeclared.FORMAT_VERSION);

    //NOTE: any container here may get new fields at its end: they are skipped by a reader which
    //      doesn't know about them and keep their defaults if the file doesn't have them
    reader.BeginContainer();

    int required_bindings_len = reader.BeginContainer();
    for(int i = 0; i < required_bindings_len; ++i)
    {
      string name = "";
      string version = "";
      reader.BeginContainer();
      reader.ReadString(ref name);
      reader.ReadString(ref version);
      reader.EndContainer();
      required_bindings.Add((name, version));
    }
    reader.EndContainer();

    int blobs_len = reader.BeginContainer();
    for(int i = 0; i < blobs_len; ++i)
    {
      var blob = new Blob();
      reader.BeginContainer();
      reader.ReadI64(ref blob.offset);
      reader.ReadI32(ref blob.stored_len);
      reader.ReadU8(ref blob.codec);
      reader.ReadI32(ref blob.unpacked_len);
      reader.EndContainer();
      blobs.Add(blob);
    }
    reader.EndContainer();

    int entries_len = reader.BeginContainer();
    for(int i = 0; i < entries_len; ++i)
    {
      string name = "";
      var ent = new Entry();
      reader.BeginContainer();
      reader.ReadString(ref name);
      reader.ReadI32(ref ent.blob);
      reader.ReadI32(ref ent.offset);
      reader.ReadI32(ref ent.len);
      reader.EndContainer();

      if(ent.blob < 0 || ent.blob >= blobs.Count ||
         ent.offset < 0 || ent.len < 0 || ent.offset + (long)ent.len > blobs[ent.blob].unpacked_len)
        throw new Exception("Bad module location: " + name);
      if(name2entry.ContainsKey(name))
        throw new Exception("Key already exists: " + name);
      name2entry.Add(name, ent);
      ++blobs[ent.blob].modules_num;
    }
    reader.EndContainer();

    reader.EndContainer();

    data_pos = source.Position;
  }

  public ModuleDeclared Load(string module_name, INamedResolver resolver)
  {
    if(!name2entry.TryGetValue(module_name, out var entry))
      return null;

    var blob = blobs[entry.blob];

    if(blob.codec == CODEC_RAW)
    {
      var bytes = ArrayPool<byte>.Shared.Rent(entry.len);
      ReadAll(source, data_pos + blob.offset + entry.offset, bytes, entry.len);
      module_stream.SetData(bytes, 0, entry.len);
      ArrayPool<byte>.Shared.Return(bytes);
    }
    else if(blob.codec == CODEC_LZ4)
    {
      var unpacked = blob.unpacked;
      if(unpacked == null)
      {
        var lz_buf = ArrayPool<byte>.Shared.Rent(blob.stored_len);
        ReadAll(source, data_pos + blob.offset, lz_buf, blob.stored_len);
        lz_stream.SetData(lz_buf, 0, blob.stored_len);
        ArrayPool<byte>.Shared.Return(lz_buf);

        bool shared = blob.modules_num > 1;
        unpacked = shared ? new byte[blob.unpacked_len] : ArrayPool<byte>.Shared.Rent(blob.unpacked_len);
        decoder.Reset(lz_stream);
        ReadAll(decoder, -1, unpacked, blob.unpacked_len);
        if(shared)
          blob.unpacked = unpacked;
      }

      module_stream.SetData(unpacked, entry.offset, entry.len);
      if(blob.unpacked == null)
        ArrayPool<byte>.Shared.Return(unpacked);
    }
    else
      throw new Exception("Unknown codec: " + blob.codec);

    return ModuleDeclared.FromStream(types, module_stream, resolver);
  }

  static void ReadAll(Stream src, long pos, byte[] dst, int len)
  {
    if(pos != -1)
      src.Position = pos;

    int total = 0;
    while(total < len)
    {
      int read = src.Read(dst, total, len - total);
      if(read <= 0)
        throw new Exception("Unexpected end of data");
      total += read;
    }
  }
}

public class CachingModuleLoader : IModuleLoader
{
  Types types;
  IModuleLoader loader;

  Dictionary<string, MemoryStream> name2prefab = new ();

  public int Count => name2prefab.Count;
  public int Hits => hits;
  public int Misses => misses;
  int hits;
  int misses;

  public CachingModuleLoader(Types types, IModuleLoader loader)
  {
    this.types = types;
    this.loader = loader;
  }

  public ModuleDeclared Load(string module_name, INamedResolver resolver)
  {
    lock(name2prefab)
    {
      if(!name2prefab.TryGetValue(module_name, out var ms))
      {
        ++misses;
        var module = loader.Load(module_name, resolver);
        ms = new MemoryStream();
        module.ToStream(ms, leave_open: true);
        name2prefab[module_name] = ms;
      }
      else
        ++hits;

      ms.Position = 0;
      return ModuleDeclared.FromStream(types, ms, resolver);
    }
  }
}

}
