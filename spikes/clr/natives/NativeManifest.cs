using System.Collections.Generic;
using Newtonsoft.Json;

namespace bhl.spike.clr
{

// What a BHL symbol is in C#. The emitter needs one thing a binding symbol doesn't carry: the
// C# member behind it. UnityBHL's BindGen already knows it - MethodDecl.Target/Name/Native,
// FieldDecl.Native, ClassDecl.NativeType - so it can write this file out and the emitter can
// read it without the two ever referencing each other.
//
// A class's own C# type isn't here: ClassSymbolNative already carries it, BindGen passes
// typeof(T) when it constructs one.
public class NativeManifest
{
  public class Entry
  {
    //NOTE: the BHL path, "nat_add" or "Unit.Damage"
    public string bhl;
    //NOTE: only for a global func, a member's type comes from the class symbol
    public string type;
    //NOTE: the C# member, which [BhlNative] may have renamed away from the BHL one
    public string member;
  }

  public List<Entry> entries = new List<Entry>();

  [JsonIgnore]
  Dictionary<string, Entry> _by_path;

  public void Add(string bhl, string type, string member)
  {
    entries.Add(new Entry() { bhl = bhl, type = type, member = member });
    _by_path = null;
  }

  public Entry Find(string bhl)
  {
    if(_by_path == null)
    {
      _by_path = new Dictionary<string, Entry>();
      foreach(var e in entries)
        _by_path[e.bhl] = e;
    }

    Entry res;
    return _by_path.TryGetValue(bhl, out res) ? res : null;
  }

  public string ToJson()
  {
    return JsonConvert.SerializeObject(this, Formatting.Indented);
  }

  public static NativeManifest FromJson(string json)
  {
    return JsonConvert.DeserializeObject<NativeManifest>(json);
  }
}

}
