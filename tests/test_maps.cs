using System;
using System.Collections.Generic;
using System.Text;
using bhl;
using Xunit;

public class TestMaps : BHL_TestBase
{
  [Fact]
  public void TestSimpleDeclare()
  {
    string bhl = @"
    [string]int m = []
    ";

    var c = Compile(bhl);

    var expected =
        new ModuleCompiler()
          .UseInit()
          .EmitChain(Opcodes.New, new int[] { TypeIdx(c, c.ns.TMap("string", "int")) })
          .EmitChain(Opcodes.MakeRef, new int[] { 0 })
          .EmitChain(Opcodes.SetGVar, new int[] { 0 })
      ;

    AssertEqual(c, expected);
  }

  [Fact]
  public void TestCanBeNull()
  {
    {
      string bhl = @"
      func bool test() {
        [string]int m
        return m == null
      }
      ";
      var vm = MakeVM(bhl);
      Assert.True(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }

    {
      string bhl = @"
      func bool test() {
        [string]int m = []
        return m == null
      }
      ";
      var vm = MakeVM(bhl);
      Assert.False(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestCountEmpty()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      return m.Count
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(0, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSimpleReadWrite()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      m[""hey""] = 42
      return m[""hey""]
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSimpleInitWithJson()
  {
    {
      string bhl = @"

      func int test()
      {
        [string]int m = [[""hey"", 42]]
        return m[""hey""]
      }
      ";

      var vm = MakeVM(bhl);
      Assert.Equal(42, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func int test()
      {
        [string]int m = [[""hey"", 42], [""foo"", 14], [""hey"", 43]]
        return m[""hey""]
      }
      ";

      var vm = MakeVM(bhl);
      Assert.Equal(43, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func int test()
      {
        [string]int m = [[""hey"", 42], [""foo"", 14], [""hey"", 43]]
        return m[""foo""]
      }
      ";

      var vm = MakeVM(bhl);
      Assert.Equal(14, Execute(vm, "test").Stack.Pop().num);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestComplexInitWithJson()
  {
    string bhl = @"

    [string]int m = [[""hey"", 42], [""foo"", 14], [""hey"", 43]]

    func int test1() {
      return m[""hey""]
    }
    func int test2() {
      return m[""foo""]
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(43, Execute(vm, "test1").Stack.Pop().num);
    Assert.Equal(14, Execute(vm, "test2").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMissingKeyVariable()
  {
    {
      string bhl = @"
      [string]int m = [[""hey"", 42], [""foo"", 14], [""hey"", 43]]

      func int test() {
        return m[kek]
      }
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"symbol 'kek' not resolved",
        new PlaceAssert(bhl, @"
        return m[kek]
-----------------^"
        )
      );
    }
  }

  [Fact]
  public void TestInitErrorsWithJson()
  {
    {
      string bhl = @"
      [string]int m = [""hey""]
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"[k, v] expected",
        new PlaceAssert(bhl, @"
      [string]int m = [""hey""]
----------------------^"
        )
      );
    }

    {
      string bhl = @"
      [string]int m = [""hey"", 1]
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"[k, v] expected",
        new PlaceAssert(bhl, @"
      [string]int m = [""hey"", 1]
----------------------^"
        )
      );
    }

    {
      string bhl = @"
      [string]int m = [[""hey""]]
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"[k, v] expected",
        new PlaceAssert(bhl, @"
      [string]int m = [[""hey""]]
-----------------------^"
        )
      );
    }

    {
      string bhl = @"
      [string]int m = [[""hey"", 1], [""hey""]]
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"[k, v] expected",
        new PlaceAssert(bhl, @"
      [string]int m = [[""hey"", 1], [""hey""]]
-----------------------------------^" /*taking into account ""*/
        )
      );
    }

    {
      string bhl = @"
      [string]int m = [[1, ""hey""]]
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"incompatible types: 'string' and 'int'",
        new PlaceAssert(bhl, @"
      [string]int m = [[1, ""hey""]]
------------------------^"
        )
      );
    }
  }

  [Fact]
  public void TestCountSeveral()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      m[""hey""] = 42
      m[""bar""] = 14
      return m.Count
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(2, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestWriteAtTheSameKey()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      m[""hey""] = 42
      m[""hey""] = 14
      return m[""hey""]
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(14, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestRemoveNonExisting()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      m.Remove(""hey"")
      return m.Count
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(0, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestRemove()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      m[""foo""] = 42
      m[""hey""] = 14
      m.Remove(""foo"")
      return m.Count
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(1, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestClear()
  {
    string bhl = @"

    func int test()
    {
      [string]int m = []
      m[""hey""] = 42
      m[""bar""] = 14
      m.Clear()
      return m.Count
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(0, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestContains()
  {
    {
      string bhl = @"

      func bool test()
      {
        [string]int m = []
        return m.Contains(""hey"")
      }
      ";

      var vm = MakeVM(bhl);
      Assert.False(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func bool test()
      {
        [string]int m = []
        m[""hey""] = 42
        return m.Contains(""hey"")
      }
      ";

      var vm = MakeVM(bhl);
      Assert.True(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func bool test()
      {
        [string]int m = []
        m[""hey""] = 42
        m.Remove(""hey"")
        return m.Contains(""hey"")
      }
      ";

      var vm = MakeVM(bhl);
      Assert.False(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func bool test()
      {
        [string]int m = []
        m[""hey""] = 42
        m.Remove(""bar"")
        return m.Contains(""hey"")
      }
      ";

      var vm = MakeVM(bhl);
      Assert.True(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func bool test()
      {
        [string]int m = []
        m[""hey""] = 42
        m.Clear()
        return m.Contains(""hey"")
      }
      ";

      var vm = MakeVM(bhl);
      Assert.False(Execute(vm, "test").Stack.Pop().bval);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestTryGetNoValue()
  {
    {
      string bhl = @"

      func bool,int test()
      {
        [string]int m = []
        return m.TryGet(""bar"")
      }
      ";

      var vm = MakeVM(bhl);
      var stack =  Execute(vm, "test").Stack;
      bool ok = stack.Pop();
      double num = stack.Pop();
      Assert.False(ok);
      Assert.Equal(0, num);
      CommonChecks(vm);
    }

    {
      string bhl = @"

      func bool,int test()
      {
        [string]int m = []
        m[""hey""] = 14
        return m.TryGet(""bar"")
      }
      ";

      var vm = MakeVM(bhl);
      var stack =  Execute(vm, "test").Stack;
      bool ok = stack.Pop();
      double num = stack.Pop().num;
      Assert.False(ok);
      Assert.Equal(0, num);
      CommonChecks(vm);
    }
  }

  [Fact]
  public void TestTryGetOk()
  {
    string bhl = @"

    func bool,int test()
    {
      [string]int m = []
      m[""hey""] = 14
      m[""bar""] = 4
      return m.TryGet(""hey"")
    }
    ";

    var vm = MakeVM(bhl);
    var stack =  Execute(vm, "test").Stack;
    bool ok = stack.Pop().bval;
    double num = stack.Pop().num;
    Assert.True(ok);
    Assert.Equal(14, num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestTryGetInSubCall()
  {
    string bhl = @"

    func bool,int get() {
      [string]int m = []
      m[""hey""] = 10
      return m.TryGet(""hey"")
    }

    func int test() {
      bool ok,int v = get()
      if(ok){
        return v+1
      } else {
        return 0
      }
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(11, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSimpleForeach()
  {
    string bhl = @"
    func test()
    {
      [string]int m = [[""hey"", 14], [""bar"", 4]]
      foreach(string k,int v in m) {
        trace(k + "":"" + (string)v + "";"")
      }
    }
    ";

    var log = new StringBuilder();
    var ts_fn = new Action<Types>((ts) => { BindTrace(ts, log); });

    var vm = MakeVM(bhl, ts_fn);
    Execute(vm, "test");
    AssertEqual(log.ToString(), "hey:14;bar:4;");
    CommonChecks(vm);
  }

  [Fact]
  public void TestForeachChecks()
  {
    {
      string bhl = @"
      func test()
      {
        [string]int m
        foreach(int v in m) {
        }
      }
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"incompatible types: '[]int' and '[string]int'",
        new PlaceAssert(bhl, @"
        foreach(int v in m) {
-------------------------^"
        )
      );
    }

    {
      string bhl = @"
      func test()
      {
        []int m
        foreach(int k,int v in m) {
        }
      }
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"incompatible types: '[int]int' and '[]int'",
        new PlaceAssert(bhl, @"
        foreach(int k,int v in m) {
-------------------------------^"
        )
      );
    }

    {
      string bhl = @"
      func test()
      {
        [string]int m
        foreach(int k,string v in m) {
        }
      }
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        @"incompatible types: '[int]string' and '[string]int'",
        new PlaceAssert(bhl, @"
        foreach(int k,string v in m) {
----------------------------------^"
        )
      );
    }
  }

  [Fact]
  public void TestVarInMap()
  {
    string bhl = @"
    func int test1() {
      [string]int m = []
      string s1 = ""hey""
      string s2 = ""wow""
      m[s1] = 10
      m[s2] = 20
      return m[s2]
    }

    class Foo {
    }

    func int test2() {
      [Foo]int m = []
      Foo f1 = {}
      Foo f2 = {}
      m[f1] = 10
      m[f2] = 20
      return m[f1]
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(20, Execute(vm, "test1").Stack.Pop().num);
    Assert.Equal(10, Execute(vm, "test2").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestEnumInMap()
  {
    string bhl = @"

    enum Enum {
      Bar = 1
      Foo = 2
    }

    func int test1() {
      [Enum]int m = []
      m[Enum.Bar] = 10
      m[Enum.Foo] = 20
      return m[Enum.Foo]
    }

    func int test2() {
      [Enum]int m = []
      m[Enum.Bar] = 10
      m[Enum.Foo] = 20
      return m[Enum.Bar]
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal(20, Execute(vm, "test1").Stack.Pop().num);
    Assert.Equal(10, Execute(vm, "test2").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMixMapsAndLists()
  {
    string bhl = @"
    enum Id {
      Bar = 10
      Foo = 20
    }

    [Id]int nums = []
    [int]int nums2 = []

    func test1() {
      nums[Id.Bar] = 2
      nums[Id.Foo] = 1

      []Id ids = []
      foreach(Id id, int n in nums) {
        //NOTE: interested only in a specific item
        if(n == 2) {
          ids.Add(id)
          trace(""add:"" + (string)ids[ids.Count-1] + "";"")
        }
      }

      for(int i=0;i<ids.Count;i++) {
        bool ok, int _ = nums.TryGet(ids[i])
        if(ok) {
          nums.Remove(ids[i])
        }
      }

      foreach(Id id, int n in nums) {
        trace(""map:"" + (string)id + ""->"" + (string)n + "";"")
      }
    }

    func test2() {
      nums2[10] = 2
      nums2[20] = 1

      []int ids = []
      foreach(int id, int n in nums2) {
        //NOTE: interested only in a specific item
        if(n == 2) {
          ids.Add(id)
          trace(""add:"" + (string)ids[ids.Count-1] + "";"")
        }
      }

      for(int i=0;i<ids.Count;i++) {
        bool ok, int _ = nums2.TryGet(ids[i])
        if(ok) {
          nums2.Remove(ids[i])
        }
      }

      foreach(int id, int n in nums2) {
        trace(""map:"" + (string)id + ""->"" + (string)n + "";"")
      }
    }
    ";

    var log = new StringBuilder();
    var ts_fn = new Action<Types>((ts) =>
    {
      BindTrace(ts, log);
      BindLog(ts);
    });

    var vm = MakeVM(bhl, ts_fn);

    Execute(vm, "test1");
    AssertEqual(log.ToString(), "add:10;map:20->1;");
    log.Clear();

    Execute(vm, "test2");
    AssertEqual(log.ToString(), "add:10;map:20->1;");
    log.Clear();

    CommonChecks(vm);
  }

  [Fact]
  public void TestValueIsClonedOnceStoredInMap()
  {
    string bhl = @"
    func test()
    {
      [int]int m = []
      for(int i=0;i<3;i++) {
        m[i] = i
      }

      int local_var_garbage = 10
      foreach(int k,int v in m) {
        trace((string)k + ""->"" + (string)v + "";"")
      }

      for(int i=0;i<m.Count;i++) {
        m[i] = i
      }

      int local_var_garbage2 = 20
      foreach(int k,int v in m) {
        trace((string)k + ""->"" + (string)v + "";"")
      }
    }
    ";

    var log = new StringBuilder();
    var ts_fn = new Action<Types>((ts) => { BindTrace(ts, log); });

    var vm = MakeVM(bhl, ts_fn);
    Execute(vm, "test");
    AssertEqual(log.ToString(), "0->0;1->1;2->2;0->0;1->1;2->2;");
    CommonChecks(vm);
  }

  [Fact]
  public void TestNonExistingClass()
  {
    {
      string bhl = @"

      func [Foo]int fetch() {
        return null
      }

      func test() {
        [Foo]int fs = fetch()
      }
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        "type 'Foo' not found",
        new PlaceAssert(bhl, @"
      func [Foo]int fetch() {
-----------^"
        )
      );
    }

    {
      string bhl = @"

      func [int]Foo fetch() {
        return null
      }

      func test() {
        [int]Foo fs = fetch()
      }
      ";

      AssertError<Exception>(
        delegate() { Compile(bhl); },
        "type 'Foo' not found",
        new PlaceAssert(bhl, @"
      func [int]Foo fetch() {
-----------^"
        )
      );
    }
  }

  [Fact]
  public void TestValMap()
  {
    var vm = new VM();

    var map = ValMap.New(vm);

    var k1 = Val.NewStr("1");
    var k2 = Val.NewStr("2");

    map[k1] = 10;
    map[k2] = 1;

    Assert.Equal(2, map.Count);

    (map[k1], map[k2]) = (map[k2], map[k1]);
    Assert.Equal(1, map[k1].num);
    Assert.Equal(10, map[k2].num);

    map.Remove(k1);
    Assert.Single(map);
    Assert.Equal(10, map[k2].num);

    map.Release();

    CommonChecks(vm);
  }

  [Fact]
  public void TestForeachOverwritesValues()
  {
    //NOTE: Unity's Mono used to throw 'Collection was modified' here, .NET Core never did
    string bhl = @"
    func string test()
    {
      [string]int m = [[""a"", 1], [""b"", 2]]
      foreach(string k,int v in m) {
        m[k] = v * 10
      }
      return (string)m[""a""] + "";"" + (string)m[""b""]
    }
    ";

    var vm = MakeVM(bhl);
    Assert.Equal("10;20", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestMapEnumerationDoesNotAllocatePerEntry()
  {
    var vm = new VM();
    var map_type = new GenericMapTypeSymbol(new Origin(), Types.Int, Types.Int);
    var map = ValMap.New(vm);
    for(int i = 0; i < 1000; ++i)
      map.ReplaceAt(Val.NewInt(i), Val.NewInt(i * 2));
    var mv = Val.NewObj(map, map_type);

    //NOTE: as BHL foreach does, only the enumerator itself is boxed
    double sum = 0;
    long Iterate()
    {
      long before = GC.GetAllocatedBytesForCurrentThread();
      var en = Val.NewObj(map_type.MapGetEnumerator(mv), null);
      while(map_type.MapEnumeratorNext(en))
      {
        map_type.MapEnumeratorCurrent(en, out var k, out var v);
        sum += k.num + v.num;
      }
      return GC.GetAllocatedBytesForCurrentThread() - before;
    }
    Iterate();
    var allocated = Iterate();
    Assert.Equal(2 * 3 * 999 * 1000 / 2, sum);
    //NOTE: about 144 bytes per entry when Key and Value were boxed
    Assert.True(allocated < 1000, $"allocated {allocated} bytes");

    map.Release();
    CommonChecks(vm);
  }

  [Fact]
  public void TestMapWrittenThroughWiderTypeChecksEntries()
  {
    string bhl = @"
    func test()
    {
      [string]int m = []
      [any]any k = m
      k[1] = 2
    }
    ";
    var vm = MakeVM(bhl);
    var err = Assert.Throws<VM.Error>(() => Execute(vm, "test"));
    Assert.StartsWith("Invalid map entry: 'int' => 'int' can't be stored in '[string]int'", err.Message);

    bhl = @"
    func int test()
    {
      [string]int m = []
      [any]any k = m
      k[""a""] = 2
      return m[""a""]
    }
    ";
    vm = MakeVM(bhl);
    Assert.Equal(2, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestValMapScalarKeyNeverEqualsNonScalar()
  {
    var cmp = ValMap.DefaultComparer.Instance;
    Assert.False(cmp.Equals(Val.NewInt(0), Val.NewStr("x")));
    Assert.False(cmp.Equals(Val.NewStr("x"), Val.NewInt(0)));
    Assert.True(cmp.Equals(Val.NewInt(1), Val.NewInt(1)));
    Assert.True(cmp.Equals(Val.NewStr("x"), Val.NewStr("x")));
  }

  class Key : IRefcounted
  {
    public int id;
    public int refs { get; private set; } = 1;
    public Key(int id) { this.id = id; }
    public void Retain() { ++refs; }
    public void Release() { --refs; }
  }

  class KeyById : IEqualityComparer<Val>
  {
    public bool Equals(Val a, Val b) => ((Key)a.obj).id == ((Key)b.obj).id;
    public int GetHashCode(Val v) => ((Key)v.obj).id;
  }

  [Fact]
  public void TestValMapRemoveReleasesTheStoredKey()
  {
    var vm = new VM();
    var map = ValMap.New(vm);
    map.KeyComparer = new KeyById();

    var stored = new Key(1);
    map.ReplaceAt(Val.NewObj(stored, null), Val.NewInt(10));
    Assert.Equal(2, stored.refs);

    //NOTE: another object equal to the stored key
    var other = new Key(1);
    Assert.True(map.Remove(Val.NewObj(other, null)));
    Assert.Equal(1, stored.refs);
    Assert.Equal(1, other.refs);

    map.Release();
    CommonChecks(vm);
  }

  class RefcItem : IRefcounted
  {
    public int refs { get; private set; } = 1;
    public void Retain() { ++refs; }
    public void Release() { --refs; }
  }

  static NativeMapTypeSymbol<string, int> DefineMapStrInt(Types ts)
  {
    return NativeMapTypeSymbol.DefineOnce<string, int>(ts.ns, "Map_string_int",
      (v) => v.str, (t, n) => Val.NewStr(n), (v) => (int)v.num, (t, n) => Val.NewInt(n), Types.String, Types.Int);
  }

  [Fact]
  public void TestValMapIndexerTakesOver()
  {
    var vm = new VM();
    var item = new RefcItem();
    var other = new RefcItem();
    var map = ValMap.New(vm);

    item.Retain();
    map[Val.NewStr("a")] = Val.NewObj(item, Types.Any);
    Assert.Equal(2, item.refs);

    //NOTE: the value it replaces is released
    other.Retain();
    map[Val.NewStr("a")] = Val.NewObj(other, Types.Any);
    Assert.Equal(1, item.refs);
    Assert.Equal(2, other.refs);

    map.Release();
    Assert.Equal(1, other.refs);
    CommonChecks(vm);
  }

  [Fact]
  public void TestNativeMapIsLive()
  {
    string bhl = @"
    func int test()
    {
      [string]int m = Scores()
      int sum = m[""a""] * 1000 + m.Count * 100
      foreach(string k,int v in m) {
        sum += v
      }
      m[""c""] = 3
      m.Add(""d"", 4)
      m.Remove(""a"")
      bool ok,int b = m.TryGet(""b"")
      if(ok && m.Contains(""c"") && !m.Contains(""a"")) {
        sum += b * 10
      }
      return sum
    }
    ";

    var scores = new Dictionary<string, int>() { { "a", 1 }, { "b", 2 } };

    var ts_fn = new Action<Types>((ts) =>
    {
      var map_type = DefineMapStrInt(ts);
      var fn = new FuncSymbolNative(new Origin(), "Scores", ts.TMap("string", "int"),
        (exec, args_info) =>
        {
          var rv = new Val();
          map_type.SetMap(ref rv, scores);
          exec.stack.Push(rv);
          return null;
        }
      );
      ts.ns.Define(fn);
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(1000 + 200 + 3 + 20, Execute(vm, "test").Stack.Pop().num);
    //NOTE: the script changed the C# dictionary itself
    Assert.Equal(new Dictionary<string, int>() { { "b", 2 }, { "c", 3 }, { "d", 4 } }, scores);
    CommonChecks(vm);
  }

  [Fact]
  public void TestNativeMapValueReadKeepsItsRefs()
  {
    string bhl = @"
    func int test()
    {
      [string]any m = Items()
      any x = m[""a""]
      bool ok,any y = m.TryGet(""a"")
      foreach(string k,any z in m) {
        y = z
      }
      return m.Count
    }
    ";

    var item = new RefcItem();
    var items = new Dictionary<string, object>() { { "a", item } };
    int refs_before = item.refs;

    var ts_fn = new Action<Types>((ts) =>
    {
      var map_type = NativeMapTypeSymbol.DefineOnce<string, object>(ts.ns, "Map_string_any",
        (v) => v.str, (t, n) => Val.NewStr(n),
        (v) => v.obj, (t, n) => { var v = Val.NewObj(n, Types.Any); v._refc?.Retain(); return v; },
        Types.String, Types.Any);
      var fn = new FuncSymbolNative(new Origin(), "Items", ts.TMap("string", "any"),
        (exec, args_info) =>
        {
          var rv = new Val();
          map_type.SetMap(ref rv, items);
          exec.stack.Push(rv);
          return null;
        }
      );
      ts.ns.Define(fn);
    });

    var vm = MakeVM(bhl, ts_fn);
    Assert.Equal(1, Execute(vm, "test").Stack.Pop().num);
    Assert.Equal(refs_before, item.refs);
    CommonChecks(vm);
  }

  [Fact]
  public void TestNativeMapCopyTo()
  {
    var ts = new Types();
    var map_type = DefineMapStrInt(ts);
    var bhl_type = (MapTypeSymbol)ts.TMap("string", "int").Get();

    var vm = new VM(ts);
    var vals = ValMap.New(vm);
    vals.ReplaceAt(Val.NewStr("a"), Val.NewInt(1));
    vals.ReplaceAt(Val.NewStr("b"), Val.NewInt(2));
    var src = Val.NewObj(vals, bhl_type);
    var expected = new Dictionary<string, int>() { { "a", 1 }, { "b", 2 } };

    //NOTE: a null one is created
    Dictionary<string, int> map = null;
    map_type.CopyTo(src, ref map);
    Assert.Equal(expected, map);

    //NOTE: an existing one is replaced by a new dictionary and is left as it was
    var old = map;
    old["z"] = 9;
    map_type.CopyTo(src, ref map);
    Assert.NotSame(old, map);
    Assert.Equal(expected, map);
    Assert.Equal(3, old.Count);

    //NOTE: a map assigned to itself is left as is
    var same = map;
    map_type.CopyTo(Val.NewObj(map, map_type), ref map);
    Assert.Same(same, map);

    //NOTE: an IDictionary one gets a Dictionary, one of another class is refilled in place
    IDictionary<string, int> imap = null;
    map_type.CopyTo(src, ref imap);
    Assert.IsType<Dictionary<string, int>>(imap);
    Assert.Equal(expected, imap);
    imap = new SortedDictionary<string, int>() { { "z", 9 } };
    var sorted = imap;
    map_type.CopyTo(src, ref imap);
    Assert.Same(sorted, imap);
    Assert.Equal(expected, imap);

    //NOTE: null makes it null
    map_type.CopyTo(new Val(), ref map);
    Assert.Null(map);

    vals.Release();
    CommonChecks(vm);
  }

  [Fact]
  public void TestNativeMapCopyToOfNativeMapSkipsConversions()
  {
    var ts = new Types();
    var map_type = NativeMapTypeSymbol.DefineOnce<string, int>(ts.ns, "Map_string_int",
      (v) => throw new Exception("val2key"), (t, n) => throw new Exception("key2val"),
      (v) => throw new Exception("val2native"), (t, n) => throw new Exception("native2val"), Types.String, Types.Int);

    var from = new Dictionary<string, int>() { { "a", 1 } };
    var map = new Dictionary<string, int>() { { "z", 9 } };
    map_type.CopyTo(Val.NewObj(from, map_type), ref map);
    Assert.NotSame(from, map);
    Assert.Equal(from, map);
  }
}
