using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class TestGenerics : BHL_TestBase
{
  const string Sort = @"
    func sort<T>([]T arr, func bool(T, T) less) {
      quick_sort(arr, 0, arr.Count - 1, less)
    }

    func quick_sort<T>([]T arr, int from, int to, func bool(T, T) less) {
      if(from >= to) {
        return
      }
      T pivot = arr[from]
      int i = from
      int j = to
      while(i <= j) {
        while(less(arr[i], pivot)) {
          i += 1
        }
        while(less(pivot, arr[j])) {
          j -= 1
        }
        if(i <= j) {
          T tmp = arr[i]
          arr[i] = arr[j]
          arr[j] = tmp
          i += 1
          j -= 1
        }
      }
      quick_sort(arr, from, j, less)
      quick_sort(arr, i, to, less)
    }
    ";

  const string UseSort = @"
    class Unit {
      string name
      int hp
    }

    func string ints() {
      []int arr = [5, 3, 9, 1, 5, 7, 2, 8]
      sort(arr, func bool(int a, int b) { return a < b })
      string s = """"
      int sum = 0
      foreach(int n in arr) {
        s += (string)n
        sum += n
      }
      return s + "":"" + (string)sum
    }

    func bool longer(string a, string b) {
      return a.Count > b.Count
    }

    func string strings() {
      []string arr = [""bb"", ""a"", ""dddd"", ""ccc""]
      sort(arr, longer)
      return arr[0] + arr[1] + arr[2] + arr[3]
    }

    func string units() {
      []Unit arr = [{name: ""orc"", hp: 30}, {name: ""elf"", hp: 10}, {name: ""ent"", hp: 90}]
      sort(arr, func bool(Unit a, Unit b) { return a.hp > b.hp })
      return arr[0].name + arr[1].name + arr[2].name
    }
    ";

  void CheckSort(VM vm)
  {
    Assert.Equal("12355789:40", Execute(vm, "ints").Stack.Pop().str);
    Assert.Equal("ddddcccbba", Execute(vm, "strings").Stack.Pop().str);
    Assert.Equal("entorcelf", Execute(vm, "units").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestSort()
  {
    CheckSort(MakeVM(Sort + UseSort));
  }

  [Fact]
  public async Task TestSortFromAnotherModule()
  {
    var files = MakeFiles(new Dictionary<string, string>()
    {
      { "algo.bhl", Sort },
      { "main.bhl", "import \"algo\"\n" + UseSort }
    });

    var vm = await MakeVM(files, use_cache: true);
    vm.LoadModule("main");
    CheckSort(vm);

    //the generic function is compiled already, its signature is from the cache
    System.IO.File.AppendAllText(files[1], "\nfunc int more() {\n[]int a = [2, 1]\nsort(a, func bool(int x, int y) { return x < y })\nreturn a[0]\n}\n");
    System.IO.File.SetLastWriteTimeUtc(files[1], DateTime.UtcNow.AddSeconds(1));
    var exec = new CompilationExecutor();
    vm = await MakeVM(files, use_cache: true, executor: exec);
    Assert.Equal(1, exec.cache_hits);
    Assert.Equal(1, exec.cache_miss);
    vm.LoadModule("main");
    Assert.Equal(1, Execute(vm, "more").Stack.Pop().num);
    CheckSort(vm);
  }

  [Fact]
  public void TestTypeIsInferredForTheResult()
  {
    var vm = MakeVM(@"
    func T pick<T>(bool first, T a, T b) {
      return first ? a : b
    }

    func []R map<T, R>([]T arr, func R(T) fn) {
      []R res = []
      foreach(T item in arr) {
        res.Add(fn(item))
      }
      return res
    }

    func T, K both<K, T>(K k, T t) {
      return t, k
    }

    func T, K cross<T, K>(T t, K k) {
      return both(k, t)
    }

    func swap<T>(ref T a, ref T b) {
      T tmp = a
      a = b
      b = tmp
    }

    func bool same<T>(T a, T b) {
      return a == b
    }

    func int test() {
      int a = pick(true, 1, 2) + 10
      []int ints = [1, 2, 3]
      []string strs = map(ints, func string(int n) { return (string)(n * 2) })
      string s, int n = cross(""x"", 7)
      int x = 100
      int y = 200
      swap(ref x, ref y)
      return a + strs.Count + n + x + s.Count + (strs[2] == ""6"" ? 1000 : 0) +
        (same(""q"", ""q"") && same(1.5, 1.5) && !same(1, 2) ? 5000 : 0)
    }
    ");
    Assert.Equal(11 + 3 + 7 + 200 + 1 + 1000 + 5000, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  const string Constrained = @"
    func sort<T : comparable>([]T arr) {
      sort(arr, func bool(T a, T b) { return a < b })
    }

    func T max<T : comparable>(T a, T b) {
      return a > b ? a : b
    }

    func []T make<T : new>([]T like, int num = 2) {
      []T res = []
      for(int i = 0; i < num; i++) {
        res.Add(new T)
      }
      return res
    }

    func []K make_nested<T, K : new>([]K like, T unused) {
      var fn = func []K() {
        K one = new K
        []K res = make(num: 3, like: like)
        res.Add(one)
        return res
      }
      return fn()
    }
    ";

  const string UseConstrained = @"
    class Named {
      string name
      func Named(string name = ""none"") {
        this.name = name
      }
    }

    class Plain {
      int n
    }

    func string sorted() {
      []int ints = [5, 3, 9, 1]
      sort(ints)
      []float floats = [2.5, 0.5]
      sort(floats)
      []string strs = [""b"", ""a""]
      sort(strs, func bool(string a, string b) { return a == ""a"" })
      return (string)ints[0] + (string)ints[3] + "":"" + (string)floats[0] + strs[0] + (string)max(3, 7)
    }

    func string made() {
      []Named named = []
      []Plain plain = []
      []Color colors = []
      []Named res = make(named, 1)
      []Named nested = make_nested(named, 1)
      Plain p = make(plain)[1]
      p.n = 5
      return res[0].name + nested[3].name + (string)nested.Count + (string)p.n + (string)make(plain)[1].n + (string)make(colors).Count
    }
    ";

  void CheckConstrained(VM vm)
  {
    Assert.Equal("19:0.5a7", Execute(vm, "sorted").Stack.Pop().str);
    Assert.Equal("nonenone4502", Execute(vm, "made").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public void TestConstraints()
  {
    CheckConstrained(MakeVM(Sort + Constrained + UseConstrained, (ts) => BindColor(ts)));
  }

  [Fact]
  public async Task TestConstraintsFromAnotherModule()
  {
    var files = MakeFiles(new Dictionary<string, string>()
    {
      { "algo.bhl", Sort + Constrained },
      { "main.bhl", "import \"algo\"\n" + UseConstrained }
    });

    for(int i = 0; i < 2; ++i)
    {
      var exec = new CompilationExecutor();
      var vm = await MakeVM(files, (ts) => BindColor(ts), use_cache: true, executor: exec);
      vm.LoadModule("main");
      CheckConstrained(vm);
      System.IO.File.AppendAllText(files[1], "\nfunc foo() {}\n");
      System.IO.File.SetLastWriteTimeUtc(files[1], DateTime.UtcNow.AddSeconds(1));
      Assert.Equal(i, exec.cache_hits);
    }
  }

  [Theory]
  [InlineData("[]string a = []\n sort(a)", "type 'string' doesn't satisfy 'T : comparable' of 'sort'")]
  [InlineData("[]int a = []\n make(a)", "type 'int' doesn't satisfy 'T : new' of 'make'")]
  [InlineData("[]Arg a = []\n make(a)", "type 'Arg' has no constructor without arguments")]
  [InlineData("[]Arg a = []\n make(a, 1, 2)", "there is no argument 3, total arguments 2")]
  [InlineData("make()", "missing argument 'like'")]
  public void TestConstraintErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(@"
    class Arg {
      func Arg(int a) { }
    }
    func []T make<T : new>([]T like, int num = 2) { return like }
    func sort<T : comparable>([]T arr) { }
    func test() {
" + code + "\n}"), error);
  }

  [Fact]
  public void TestTypeArgs()
  {
    var vm = MakeVM(Constrained.Replace("sort(arr, func bool(T a, T b) { return a < b })", "") + UseConstrained.Substring(0, UseConstrained.IndexOf("func string sorted")) + @"
    class Orc : Plain {
    }

    func T create<T : new>() {
      return new T
    }

    func []T repeat<T : new>(int n) {
      []T res = []
      for(int i = 0; i < n; i++) {
        res.Add(create<T>())
      }
      return res
    }

    func T pick<T>(bool first, T a, T b) {
      return first ? a : b
    }

    func K fold<T, K>([]T arr, K init, func K(K, T) fn) {
      K acc = init
      foreach(T it in arr) {
        acc = fn(acc, it)
      }
      return acc
    }

    func bool both(bool a, bool b) {
      return a && b
    }

    func string test() {
      Orc orc = {n: 4}
      Plain plain = {n: 5}
      int a = 1
      int b = 2
      int c = 3
      return create<Named>().name + (string)repeat<Plain>(3).Count + (string)create<[]int>().Count +
        (string)pick<float>(false, 1, 1.5) + (string)pick<Plain>(true, orc, plain).n + (string)pick<Plain>(false, null, {n: 6}).n +
        (string)fold<int, float>([1, 2], 0, func float(float s, int x) { return s + x * 0.5 }) +
        (both(a < b, (c > (a))) ? ""y"" : ""n"") + (a < b && c > (b) ? ""y"" : ""n"")
    }
    ");
    Assert.Equal("none301.5461.5yy", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  const string Units = @"
    namespace game {
      interface INamed {
        func string Name()
      }

      interface IUnit : INamed {
        func int Hp()
        func Hit(int damage)
      }
    }

    func string describe(game.INamed n) {
      return n.Name()
    }

    func string name_of<T : game.INamed>(T n) {
      return n.Name() + describe(n)
    }

    func T weakest<T : game.IUnit>([]T units) {
      T best = units[0]
      foreach(T u in units) {
        if(u.Hp() < best.Hp()) {
          best = u
        }
      }
      best.Hit(damage: 1)
      name_of(best)
      return best
    }

    func []string names<T : game.IUnit>([]T units) {
      []string res = []
      foreach(T u in units) {
        var fn = func string() { return name_of(u) }
        res.Add(fn())
      }
      return res
    }
    ";

  const string UseUnits = @"
    class Unit : game.IUnit {
      int hp
      func string Name() {
        return ""unit""
      }
      func int Hp() {
        return this.hp
      }
      func Hit(int damage) {
        this.hp -= damage
      }
    }

    class Orc : game.IUnit {
      int rage
      int hp
      func int Hp() {
        return this.hp
      }
      func string Name() {
        return ""orc""
      }
      func Hit(int damage) {
        this.hp -= damage
        this.rage += damage
      }
    }

    class Boss : Orc {
      int phase
    }

    func string test() {
      []Orc orcs = [{hp: 5}, {hp: 3}]
      []Unit units = [{hp: 7}]
      []Boss bosses = [{hp: 9, phase: 2}]
      []game.IUnit mixed = [orcs[0], units[0]]
      Orc weak = weakest(orcs)
      return (string)weak.rage + (string)weak.hp + (string)weakest(units).hp + (string)weakest(bosses).phase +
        weakest(mixed).Name() + (string)orcs[0].hp + names(mixed)[1] + name_of<game.INamed>(orcs[0])
    }
    ";

  [Fact]
  public void TestInterfaceConstraint()
  {
    var vm = MakeVM(Units + UseUnits);
    Assert.Equal("1262orc4unitunitorcorc", Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestInterfaceConstraintFromAnotherModule()
  {
    var files = MakeFiles(new Dictionary<string, string>()
    {
      { "units.bhl", Units },
      { "main.bhl", "import \"units\"\n" + UseUnits }
    });

    for(int i = 0; i < 2; ++i)
    {
      var exec = new CompilationExecutor();
      var vm = await MakeVM(files, use_cache: true, executor: exec);
      vm.LoadModule("main");
      Assert.Equal("1262orc4unitunitorcorc", Execute(vm, "test").Stack.Pop().str);
      CommonChecks(vm);
      Assert.Equal(i, exec.cache_hits);
      System.IO.File.AppendAllText(files[1], "\nfunc foo() {}\n");
      System.IO.File.SetLastWriteTimeUtc(files[1], DateTime.UtcNow.AddSeconds(1));
    }

    //the constraint is checked against the signature from the cache too
    System.IO.File.AppendAllText(files[1], "\nfunc bar() {\nname_of(1)\n}\n");
    System.IO.File.SetLastWriteTimeUtc(files[1], DateTime.UtcNow.AddSeconds(2));
    var err = await Assert.ThrowsAnyAsync<Exception>(() => MakeVM(files, use_cache: true));
    Assert.Contains("type 'int' doesn't satisfy 'T : game.INamed' of 'name_of'", err.ToString());
  }

  [Fact]
  public void TestResultHasActualType()
  {
    var vm = MakeVM(@"
    class Unit {
      int hp
    }

    func []R map<T, R>([]T arr, func R(T) fn) {
      []R res = []
      foreach(T it in arr) {
        res.Add(fn(it))
      }
      return res
    }

    func []R map2<T, R>([]T arr, func R(T) fn) {
      return map(arr, fn)
    }

    func [K]V, []K, int index<K, V>([]V arr, func K(V) key) {
      [K]V res = []
      []K keys = []
      foreach(V v in arr) {
        res[key(v)] = v
        keys.Add(key(v))
      }
      return res, keys, arr.Count
    }

    func []T none<T>(T a) {
      return null
    }

    func string str(int n) {
      return (string)n
    }

    func bool test() {
      []int ints = [1, 2]
      any strs = map2(ints, str)
      []Unit units = [{hp: 3}]
      var units_map, var keys, var num = index(units, func int(Unit u) { return u.hp })
      any m = units_map
      any k = keys
      any n = none(1)
      return strs is []string && !(strs is []int) && ((([]string)strs)[1] == ""2"") && (strs as []string) != null &&
        m is [int]Unit && (([int]Unit)m)[3].hp == 3 && k is []int && num == 1 && n == null
    }
    ");
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("float f = pick(false, 1, 1.5)\n return (string)f", "1.5")]
  [InlineData("float f = pick(false, 1.5, 1)\n return (string)f", "1")]
  [InlineData("return pick(true, orc, unit).name + pick(true, unit, orc).name", "orcunit")]
  [InlineData("return pick(false, null, orc).name + (string)pick(false, orc, {name: \"b\", rage: 7}).rage", "orc7")]
  [InlineData("return pick(true, {name: \"b\"}, orc).name", "b")]
  [InlineData("return pick(b: orc, a: unit, first: false).name", "orc")]
  [InlineData("return (string)first([4, 5], 1)", "4")]
  [InlineData("return (string)fold([4, 5], 1, func int(int s, int x) { return s + x })", "10")]
  [InlineData("return first([{name: \"b\"}], unit).name", "b")]
  [InlineData("return (string)fold(ints, 0, func float(float s, int x) { return s + x * 0.5 })", "1.5")]
  [InlineData("return (string)count(1, 2, 3)", "3")]
  [InlineData("float f = last(1, 2.5)\n return (string)f", "2.5")]
  [InlineData("return last(orc, unit).name + last(null, orc).name", "unitorc")]
  [InlineData("int i = last(...ints)\n return (string)i", "2")]
  [InlineData("any a = rest(1, 2)\n return a is []int ? \"y\" : \"n\"", "y")]
  [InlineData("return pick(true, pick(false, 1, 2.5), 3) == 2.5 ? \"y\" : \"n\"", "y")]
  //[..]
  [InlineData("any a = same([1, 2])\n return a is []int ? \"y\" : \"n\"", "y")]
  [InlineData("any a = same([1, 2.5, 3])\n return a is []float ? \"y\" : \"n\"", "y")]
  [InlineData("[]float a = same([1, 2.5])\n return (string)a[0] + (string)a[1]", "12.5")]
  [InlineData("any a = same([orc, {name: \"b\"}, unit])\n return a is []Unit ? \"y\" : \"n\"", "y")]
  [InlineData("any a = same([null, orc])\n return a is []Orc ? \"y\" : \"n\"", "y")]
  [InlineData("any a = same([same([1])])[0]\n return a is []int ? \"y\" : \"n\"", "y")]
  [InlineData("return (string)calls([func int() { return 3 }, func int() { return 4 }])", "4")]
  [InlineData("return both({name: \"b\"}, [orc]).name", "b")]
  [InlineData("any a = join([1], [2, 3])\n return a is []int ? \"y\" : \"n\"", "y")]
  public void TestTypeIsInferredFromAllArguments(string code, string result)
  {
    var vm = MakeVM(Inference + code + "\n}");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("pick(true, 1, \"a\")", "incompatible types: 'int' and 'string'")]
  [InlineData("pick(true, null, 1)", "incompatible types: 'int' and 'null'")]
  [InlineData("first(ints, 1.5)", "incompatible types: 'int' and 'float'")]
  [InlineData("first(orcs, unit)", "incompatible types: 'Orc' and 'Unit'")]
  [InlineData("last(1, \"a\")", "incompatible types: 'int' and 'string'")]
  [InlineData("pick(true, {name: \"b\"}, {name: \"c\"})", "can't determine type of {..} expression")]
  [InlineData("pick(true, {foo: 1}, orc)", "foo")]
  [InlineData("last()", "type parameter 'T' can't be inferred")]
  [InlineData("int n = pick(true, 1, 1.5)", "incompatible types: 'int' and 'float'")]
  [InlineData("swap(ref i, ref f)", "incompatible types: 'int' and 'float'")]
  [InlineData("same([])", "can't determine type of [..] expression")]
  [InlineData("same([null])", "can't determine type of [..] expression")]
  [InlineData("same([{name: \"b\"}])", "can't determine type of {..} expression")]
  [InlineData("same([1, \"a\"])", "incompatible types: 'int' and 'string'")]
  [InlineData("[]float a = same([1, 2])", "incompatible types: '[]float' and '[]int'")]
  [InlineData("join([1], [2.5])", "incompatible types: 'int' and 'float'")]
  [InlineData("first([1, 2.5], 1)", "incompatible types: 'int' and 'float'")]
  [InlineData("fill(ref [1])", "can't determine type of [..] expression")]
  public void TestInferenceErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(Inference + "int i = 1\n float f = 1\n" + code + "\n return \"\"\n}"), error);
  }

  const string Inference = @"
    class Unit {
      string name
    }

    class Orc : Unit {
      int rage
    }

    func T pick<T>(bool first, T a, T b) {
      return first ? a : b
    }

    func []T same<T>([]T arr) { return arr }

    func T calls<T>([]func T() fns) { return fns[fns.Count - 1]() }

    func T both<T>(T a, []T b) { return a }

    func []T join<T>([]T a, []T b) { return same([a[0], b[0]]) }

    func fill<T>(ref []T a) { }

    func T first<T>([]T arr, T def) {
      return arr.Count > 0 ? arr[0] : def
    }

    func K fold<T, K>([]T arr, K init, func K(K, T) fn) {
      K acc = init
      foreach(T it in arr) {
        acc = fn(acc, it)
      }
      return acc
    }

    func int count<T>(...[]T items) {
      return items.Count
    }

    func T last<T>(...[]T items) {
      return items[items.Count - 1]
    }

    func any rest<T>(...[]T items) {
      return items
    }

    func swap<T>(ref T a, ref T b) {
      T tmp = a
      a = b
      b = tmp
    }

    func string test() {
      Unit unit = {name: ""unit""}
      Orc orc = {name: ""orc""}
      []Orc orcs = [orc]
      []int ints = [1, 2]
    ";

  [Fact]
  public void TestTypeParamIsAnyInTheCode()
  {
    var c = Compile("func []T wrap<T>(T a) {\n []T res = []\n return res\n }");

    var expected =
        new ModuleCompiler()
          .UseCode()
          //the hidden argument with the actual T goes first
          .EmitChain(Opcodes.Frame, new int[] { 3, 1 })
          .EmitChain(Opcodes.GetVar, new int[] { 0 })
          .EmitChain(Opcodes.NewGeneric, new int[] { 1 })
          .EmitChain(Opcodes.SetVar, new int[] { 2 })
          .EmitChain(Opcodes.GetVar, new int[] { 2 })
          .EmitChain(Opcodes.Return)
      ;
    AssertEqual(c, expected);
  }

  [Theory]
  [InlineData("sort([1, 2], func bool(string a, string b) { return true })", "incompatible types: 'string' and 'int'")]
  [InlineData("[]int arr = [1]\n sort(arr, func bool(string a, string b) { return true })", "incompatible types: 'func bool(int,int)' and 'func bool(string,string)'")]
  [InlineData("string s = id(1)", "incompatible types: 'string' and 'int'")]
  [InlineData("id(null)", "incompatible types: 'T' and 'null'")]
  [InlineData("func int(int) f = id", "generic function 'id' can only be called")]
  public void TestCallErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(Sort + "func T id<T>(T a) { return a }\n func test() {\n" + code + "\n}"), error);
  }

  [Theory]
  [InlineData("func bool f<T>(T a, T b) { return a < b }", "operator '<' cannot be applied")]
  [InlineData("func T f<T>(T a) { return a + a }", "operator '+' cannot be applied")]
  [InlineData("func T f<T>(T a) { return null }", "incompatible types: 'T' and 'null'")]
  [InlineData("func T f<T>(T a) { return 1 }", "incompatible types: 'T' and 'int'")]
  [InlineData("func T f<T>(T a) { return new T }", "declare it as 'T : new'")]
  [InlineData("func bool f<T>(T a, T b) { return f2(a, b) }\n func bool f2<T : comparable>(T a, T b) { return a < b }", "type 'T' doesn't satisfy 'T : comparable' of 'f2'")]
  [InlineData("func T f<T>(T a) { return f2(a) }\n func T f2<T : new>(T a) { return new T }", "type 'T' doesn't satisfy 'T : new' of 'f2'")]
  [InlineData("func bool f<T : comparable>(T a) { return a > 1 }", "operator '>' cannot be applied")]
  [InlineData("func T f<T : comparable>(T a) { return a + a }", "operator '+' cannot be applied")]
  [InlineData("func f<T : foo>(T a) { }", "unknown constraint 'foo'")]
  [InlineData("class Foo { }\n func f<T : Foo>(T a) { }", "unknown constraint 'Foo', expected an interface")]
  [InlineData("interface IFoo { func Foo() }\n func f<T : IFoo>(T a) { a.Bar() }", "Bar")]
  [InlineData("interface IFoo { func Foo() }\n func f<T : IFoo>(T a) { }\n func g() { f(1) }", "type 'int' doesn't satisfy 'T : IFoo' of 'f'")]
  [InlineData("interface IFoo { func Foo() }\n class A { }\n func f<T : IFoo>(T a) { }\n func g(A a) { f(a) }", "type 'A' doesn't satisfy 'T : IFoo' of 'f'")]
  [InlineData("interface IFoo { func Foo() }\n func f<T : IFoo>(T a) { }\n func g<T>(T a) { f(a) }", "type 'T' doesn't satisfy 'T : IFoo' of 'f'")]
  [InlineData("interface IFoo { func Foo() }\n func T f<T : IFoo>(IFoo a, T b) { return a }", "incompatible types: 'T' and 'IFoo'")]
  [InlineData("func T f<T : new>(T a) { return new T(1) }", "'new T' takes no arguments")]
  [InlineData("func T f<T>(T a) {\n T b\n return b\n }", "must be initialized")]
  [InlineData("func T f<T>(T a) { return (T)1 }", "incompatible types for casting: 'T' and 'int'")]
  [InlineData("func f<T>(T a) { a.foo() }", "type 'T' does not support member access")]
  [InlineData("func T f<T>(int a) { return f(a) }", "type parameter 'T' can't be inferred, specify it: 'f<..>(..)'")]
  [InlineData("func f<T>(int a) { }\n func g() { f(1) }", "type parameter 'T' can't be inferred, specify it: 'f<..>(..)'")]
  [InlineData("func f<T, K>(K a) { }\n func g() { f(1) }", "type parameter 'T' can't be inferred, specify it: 'f<..>(..)'")]
  [InlineData("func f<T, K>(K a) { }\n func g() { f<int>(1) }", "'f' has 2 type parameter(s), got 1")]
  [InlineData("func f<T : comparable>() { }\n func g() { f<string>() }", "type 'string' doesn't satisfy 'T : comparable' of 'f'")]
  [InlineData("func f<T>(T a) { }\n func g() { f<int, int>(1) }", "'f' has 1 type parameter(s), got 2")]
  [InlineData("func f<T>(T a) { }\n func g() { f<Foo>(1) }", "type 'Foo' not found")]
  [InlineData("func f<T>(T a) { }\n func g() { f<string>(1) }", "incompatible types: 'string' and 'int'")]
  //the same as in C#: it's a call, (c > (a)) makes it a comparison
  [InlineData("func f(bool a, bool b) { }\n func g(int a, int b, int c) { f(a < b, c > (a)) }", "'a' is not a function")]
  [InlineData("func f(int a) { }\n func g() { f<int>(1) }", "'f' is not a generic function")]
  [InlineData("func f(int a) { }\n func g() {\n var p = f\n p<int>(1)\n }", "a function pointer is not a generic function")]
  [InlineData("class A { }\n func g() { var a = new A<int>() }", "'A' is not a generic class")]
  [InlineData("func f<T, T>(T a) { }", "already defined type parameter 'T'")]
  [InlineData("func f<T>(T a) { }\n func T g(int a) { return a }", "type 'T' not found")]
  [InlineData("class A {\n func f<T>(T a) { }\n }", "generic methods are not supported")]
  public void TestDeclErrors(string code, string error)
  {
    AssertError<Exception>(() => Compile(code), error);
  }

  const string NullCheck = @"
    interface IFoo { }
    enum E { A = 0 }
    class C : IFoo { }
    class Box<T> {
      T v
      func bool Has() { return this.v != null }
    }
    func bool has<T>(T a) { return a != null }
    func bool no<T>(T a) { return null == a }
    func bool foo<T : IFoo>(T a) { return a != null }
    func T find<T>(any a) {
      var res = (T)a
      if(res == null) {
        return res
      }
      return res
    }
    ";

  [Theory]
  [InlineData("has(1)", true)]
  [InlineData("has(0)", true)]
  [InlineData("has(0.0)", true)]
  [InlineData("has(false)", true)]
  [InlineData("has(E.A)", true)]
  [InlineData("no(0)", false)]
  [InlineData("has(\"\")", true)]
  [InlineData("has<string>(null)", false)]
  [InlineData("has(new C)", true)]
  [InlineData("has<C>(null)", false)]
  [InlineData("no<C>(null)", true)]
  [InlineData("has<[]int>([1])", true)]
  [InlineData("has<[]int>(null)", false)]
  [InlineData("has<func()>(null)", false)]
  [InlineData("has<any>(null)", false)]
  [InlineData("has<any>(0)", true)]
  [InlineData("foo(new C)", true)]
  [InlineData("foo<C>(null)", false)]
  [InlineData("(new Box<C>).Has()", false)]
  [InlineData("find<C>(null) == null", true)]
  [InlineData("find<C>(new C) != null", true)]
  public void TestNullCheck(string expr, bool result)
  {
    var vm = MakeVM(NullCheck + "func bool test() { return " + expr + " }");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Fact]
  public void TestComparableIsNotComparedWithNull()
  {
    AssertError<Exception>(() => Compile("func bool f<T : comparable>(T a) { return a == null }"), "incompatible types: 'T' and 'null'");
  }
}
