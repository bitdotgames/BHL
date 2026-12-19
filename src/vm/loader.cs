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
  public class Blob : marshall.IMarshallable
  {
    //from the end of the file header
    public long offset;
    public int stored_len;
    public byte codec;
    public int unpacked_len;

    //not stored
    public int modules_num;
    //NOTE: unpacked bytes of a blob shared by several modules, so it's unpacked only once
    internal byte[] unpacked;

    public void Sync(marshall.SyncContext ctx)
    {
      marshall.Marshall.Sync(ctx, ref offset);
      marshall.Marshall.Sync(ctx, ref stored_len);
      marshall.Marshall.Sync(ctx, ref codec);
      marshall.Marshall.Sync(ctx, ref unpacked_len);
    }
  }

  public class Entry : marshall.IMarshallable
  {
    public string name = "";
    public int blob;
    //in the unpacked blob
    public int offset;
    public int len;
    //names of the attributes used anywhere in the module, null if there are none, see Header.attrs_indexed
    public List<string> attrs;

    public void Sync(marshall.SyncContext ctx)
    {
      marshall.Marshall.Sync(ctx, ref name);
      marshall.Marshall.Sync(ctx, ref blob);
      marshall.Marshall.Sync(ctx, ref offset);
      marshall.Marshall.Sync(ctx, ref len);
      marshall.Marshall.Sync(ctx, ref attrs);
    }
  }

  public struct RequiredBinding : marshall.IMarshallable
  {
    public string name;
    public string version;

    public void Sync(marshall.SyncContext ctx)
    {
      marshall.Marshall.Sync(ctx, ref name);
      marshall.Marshall.Sync(ctx, ref version);
    }
  }

  //NOTE: what a file starts with, right after the format version. It and everything in it may
  //      get new fields at the end: a reader skips the ones it doesn't know about and keeps
  //      defaults for the ones a file doesn't have
  public class Header : marshall.IMarshallable
  {
    //NOTE: no longer used, always empty: kept for the format's sake
    public List<RequiredBinding> required_bindings = new List<RequiredBinding>();
    public List<Blob> blobs = new List<Blob>();
    public List<Entry> modules = new List<Entry>();
    //NOTE: tells a file whose modules use no attributes from one written before Entry.attrs
    public bool attrs_indexed;
    //NOTE: Types.NativesFingerprint() of the bindings the file was compiled against, 0 if not recorded
    public uint natives_fingerprint;

    public void Sync(marshall.SyncContext ctx)
    {
      marshall.Marshall.Sync(ctx, required_bindings);
      marshall.Marshall.Sync(ctx, blobs);
      marshall.Marshall.Sync(ctx, modules);
      marshall.Marshall.Sync(ctx, ref attrs_indexed);
      marshall.Marshall.Sync(ctx, ref natives_fingerprint);
    }
  }

  Types types;
  Stream source;
  long data_pos;
  Lz4DecoderStream decoder = new Lz4DecoderStream();
  MemoryStream module_stream = new MemoryStream();
  MemoryStream lz_stream = new MemoryStream();

  List<Blob> blobs;
  public IReadOnlyList<Blob> Blobs => blobs;

  Dictionary<string, Entry> name2entry = new Dictionary<string, Entry>();
  public IReadOnlyDictionary<string, Entry> Entries => name2entry;

  //false for a file compiled before the index existed: its modules must be loaded to see their attributes
  public bool AttrsIndexed { get; private set; }

  //NOTE: the file was compiled against other native bindings than the ones in Types: native calls
  //      may land on other functions. A warning, an exception if asked for
  bool strict_natives;

  public ModuleLoader(Types types, Stream source, bool strict_natives = false)
  {
    this.types = types;
    this.strict_natives = strict_natives;
    Init(source);
  }

  void Init(Stream source_)
  {
    name2entry.Clear();

    source = source_;
    source.Position = 0;

    var reader = new marshall.MsgPackDataReader(source);

    byte format_version = 0;
    reader.ReadU8(ref format_version);
    if(format_version != ModuleDeclared.FORMAT_VERSION)
      throw new Exception("Unsupported file format version: " + format_version + ", expected: " + ModuleDeclared.FORMAT_VERSION);

    var header = new Header();
    marshall.Marshall.Sync(marshall.SyncContext.NewReader(reader), ref header);

    data_pos = source.Position;

    blobs = header.blobs;
    AttrsIndexed = header.attrs_indexed;

    if(header.natives_fingerprint != 0 && types != null && header.natives_fingerprint != types.NativesFingerprint())
    {
      string msg = "the bytecode was compiled against other native bindings than the registered ones (their functions, classes or the order they are registered in differ): recompile the scripts";
      if(strict_natives)
        throw new Exception(msg);
      ErrorUtils.OutputWarning(msg);
    }

    foreach(var ent in header.modules)
    {
      if(ent.blob < 0 || ent.blob >= blobs.Count ||
         ent.offset < 0 || ent.len < 0 || ent.offset + (long)ent.len > blobs[ent.blob].unpacked_len)
        throw new Exception("Bad module location: " + ent.name);
      if(name2entry.ContainsKey(ent.name))
        throw new Exception("Key already exists: " + ent.name);
      name2entry.Add(ent.name, ent);
      ++blobs[ent.blob].modules_num;
    }
  }

  //Adds the modules having a symbol with the attribute (its full name: 'export', 'ui.hint'), in the
  //order of the file, without loading any of them. False if the file has no index of attributes
  public bool TryFindModulesWithAttr(string attr_name, List<string> modules)
  {
    if(!AttrsIndexed)
      return false;

    foreach(var kv in name2entry)
    {
      if(kv.Value.attrs != null && kv.Value.attrs.Contains(attr_name))
        modules.Add(kv.Key);
    }
    return true;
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
