using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using bhl;
using Xunit;

public class TestGenericClasses : BHL_TestBase
{
  const string Stack = @"
    interface IUnit {
      func string Name()
    }

    class Orc : IUnit {
      string name
      func string Name() { return this.name }
    }

    class Stack<T> {
      []T items
      T last

      func Stack() {
        this.items = []
      }

      func Push(T v) {
        this.items.Add(v)
        this.last = v
      }

      func T Pop() {
        T v = this.items[this.items.Count - 1]
        this.items.RemoveAt(this.items.Count - 1)
        return v
      }

      func int Count() {
        return this.items.Count
      }

      func []T Items() {
        return this.items
      }

      func Stack<T> Self() {
        return this
      }

      func PushAll(Stack<T> other) {
        foreach(T it in other.items) {
          this.Push(it)
        }
      }

      func Stack<T> Clone() {
        var res = new Stack<T>
        res.PushAll(this)
        return res
      }

      func Stack<T> Filter(func bool(T) pred) {
        Stack<T> res = {items: []}
        var add = func(T v) { res.Push(v) }
        foreach(T it in this.items) {
          if(pred(it)) {
            add(it)
          }
        }
        return res
      }

      func Stack<Stack<T>> Split() {
        var res = new Stack<Stack<T>>()
        foreach(T it in this.items) {
          Stack<T> one = func Stack<T>() { return new Stack<T> }()
          one.Push(it)
          res.Push(one)
        }
        return res
      }

      func []Stack<T> Pack() {
        []Stack<T> res = [this]
        res.Add(this.Clone())
        [string]Stack<T> named = []
        named[""a""] = this
        res.Add(named[""a""])
        return res
      }

      func Pair<string, T> Named(string name) {
        return new Pair<string, T>(name, this.last)
      }

      func Pool<Stack<T>> Stacks() {
        return new Pool<Stack<T>>
      }

      func bool Any(func bool(T) pred) {
        foreach(T it in this.items) {
          if(pred(it)) {
            return true
          }
        }
        return false
      }
    }

    class Pair<K, V> {
      K key
      V val

      func Pair(K key, V val) {
        this.key = key
        this.val = val
      }

      func Pair<K, V> Me() {
        return this
      }
    }

    class Max<T : comparable> {
      T val
      func Add(T v) {
        if(v > this.val) {
          this.val = v
        }
      }
    }

    class Names<T : IUnit> : IUnit {
      []T units
      func string Name() {
        string res = """"
        foreach(T u in this.units) {
          res = res + u.Name()
        }
        return res
      }
    }

    class Pool<T : new> {
      func T Get() {
        return new T
      }
      func T Lazy() {
        return func T() { return new T }()
      }
    }

    class Pools<T : new> {
      func Pool<T> Make() { return new Pool<T> }
      func Pool<Pool<T>> Deep() { return new Pool<Pool<T>> }
      func Pools<T> Me() { return new Pools<T> }
    }

    class Counted {
      int n
      func Counted(int n = 7) { this.n = n }
    }

    func T make<T : new>() { return new T }

    class Maker<T : new> {
      func T Make() { return make<T>() }
    }

    class Two<A : new, B : new> {
      func A, B Both() { return new A, new B }
    }

    class Event<T> {
      []func bool(T) subs
      func bool(T) last
      func Add(func bool(T) fn) {
        if(this.subs == null) {
          this.subs = []
        }
        this.subs.Add(fn)
        this.last = fn
      }
      func int Fire(T v, int from = 0) {
        int n = from
        foreach(func bool(T) fn in this.subs) {
          if(fn(v)) {
            n += 1
          }
        }
        return n
      }
      func T, int Echo(T v) { return v, 1 }
    }

    enum Kind { A = 1 B = 2 }

    func T pop<T>(Stack<T> s) { return s.Pop() }

    func Stack<T> to_stack<T>([]T arr) {
      var res = new Stack<T>
      foreach(T it in arr) {
        res.Push(it)
      }
      return res
    }

    func Stack<T> to_stack2<T>([]T arr) { return to_stack(arr) }

    func Pair<V, K> flip<K, V>(K k, V v) {
      return new Pair<V, K>(v, k)
    }

    func Pair<V, K> flip2<V, K>(V v, K k) {
      return flip(k, v)
    }

    func Stack<Stack<T>> wrap<T>(T v) {
      func Stack<T>() fn = func Stack<T>() { return new Stack<T> {items: [v]} }
      return to_stack([fn()])
    }

    func Pool<Stack<T>> pool_of<T>(T v) {
      return new Pool<Stack<T>>
    }

    func Stack<T> made<T>(T v) {
      return make<Stack<T>>()
    }

    func Stack<T> rec<T>(T v, int n) {
      if(n == 0) {
        return to_stack([v])
      }
      return rec(v, n - 1)
    }

    class Outer<A, T> {
      A a
      T val
      func Stack<T> Make() { return to_stack([this.val]) }
      func Stack<Pair<T, A>> Pairs() { return to_stack([new Pair<T, A>(this.val, this.a)]) }
    }

    func K pop2<K>(Stack<K> s) {
      K v = s.Pop()
      s.Push(v)
      return v
    }

    func string yes(bool b) { return b ? ""y"" : ""n"" }

    func string test() {
      Stack<int> ints = new Stack<int>
      ints.Push(1)
      ints.Push(2)
      any a = ints
    ";

  [Theory]
  //plain usage
  [InlineData("return (string)(ints.Pop() + ints.Pop())", "3")]
  [InlineData("var s = new Stack<string>()\n s.Push(\"a\")\n return s.Pop() + \"b\"", "ab")]
  [InlineData("return (string)ints.items[1]", "2")]
  [InlineData("return (string)ints.Self().Self().Pop()", "2")]
  [InlineData("Stack<int> b = new Stack<int>\n b.PushAll(ints)\n return (string)b.Count()", "2")]
  [InlineData("return yes(ints.Any(func bool(int i) { return i == 2 }))", "y")]
  [InlineData("var fn = ints.Push\n fn(5)\n return (string)ints.Pop()", "5")]
  [InlineData("[]Stack<int> all = [ints]\n return (string)all[0].Pop()", "2")]
  [InlineData("[string]Stack<int> all = []\n all[\"a\"] = ints\n return (string)all[\"a\"].Pop()", "2")]
  [InlineData("Max<int> m = {}\n m.Add(3)\n m.Add(2)\n return (string)m.val", "3")]
  [InlineData("Max<float> m = {val: 5}\n m.Add(3)\n return (string)m.val", "5")]
  [InlineData("var n = new Names<Orc> {units: [{name: \"a\"}, {name: \"b\"}]}\n return n.Name()", "ab")]
  [InlineData("IUnit n = new Names<Orc> {units: [{name: \"a\"}]}\n return n.Name()", "a")]
  [InlineData("IUnit n = new Names<Orc>\n return yes(n is Names<Orc>)", "y")]
  //nested
  [InlineData("var s = new Stack<Stack<int>>\n s.Push(ints)\n return (string)s.Pop().Pop()", "2")]
  [InlineData("var p = new Pair<int, Pair<string, Stack<Stack<int>>>>(1, null)\n return yes(p.val == null)", "y")]
  [InlineData("var p = new Pair<string, int>(\"a\", 3)\n return p.Me().key + (string)p.Me().val", "a3")]
  [InlineData("return (string)(16 >> 2)", "4")]
  //types in the runtime
  [InlineData("return yes(a is Stack<int>)", "y")]
  [InlineData("return yes(a is Stack<string>)", "n")]
  [InlineData("return yes(a is Stack<float>)", "n")]
  [InlineData("return yes(a as Stack<string> == null)", "y")]
  [InlineData("return (string)(a as Stack<int>).Pop()", "2")]
  [InlineData("return (string)((Stack<int>)a).Pop()", "2")]
  [InlineData("return yes(typeof(Stack<int>) == typeof(Stack<int>))", "y")]
  [InlineData("return yes(typeof(Stack<int>) == typeof(Stack<string>))", "n")]
  [InlineData("any s = new Stack<Stack<int>>\n return yes(s is Stack<Stack<int>>) + yes(s is Stack<Stack<string>>)", "yn")]
  [InlineData("any s = ints.Self()\n return yes(s is Stack<int>)", "y")]
  [InlineData("any s = ints.Items()\n return yes(s is []int)", "y")]
  [InlineData("any s = ints.items\n return yes(s is []int)", "y")]
  //default values
  [InlineData("var s = new Stack<int>\n any v = s.last\n return yes(v is int) + (string)s.last", "y0")]
  [InlineData("var s = new Stack<string>\n return \"[\" + s.last + \"]\"", "[]")]
  [InlineData("var s = new Stack<Orc>\n return yes(s.last == null)", "y")]
  //T : new
  [InlineData("return (string)(new Pool<Counted>).Get().n", "7")]
  [InlineData("var p = new Pool<Counted>\n return (string)p.Lazy().n", "7")]
  [InlineData("Pool<Counted> p = {}\n any c = p.Get()\n return yes(c is Counted)", "y")]
  [InlineData("var p = new Pool<Stack<int>>\n any c = p.Get()\n return yes(c is Stack<int>)", "y")]
  [InlineData("var p = new Maker<Counted>\n return (string)p.Make().n", "7")]
  [InlineData("return (string)make<Pool<Counted>>().Get().n", "7")]
  [InlineData("var t = new Two<Counted, Stack<int>>\n Counted c, Stack<int> s = t.Both()\n any x = s\n return (string)c.n + yes(x is Stack<int>)", "7y")]
  //members
  [InlineData("var e = new Event<int>\n e.Add(func bool(int i) { return i > 1 })\n return (string)e.Fire(2) + (string)e.Fire(1, 5) + yes(e.last(3))", "15y")]
  [InlineData("var e = new Event<string>\n string s, int n = e.Echo(\"a\")\n return s + (string)n", "a1")]
  [InlineData("var e = new Event<Kind>\n Kind k, int n = e.Echo(Kind.B)\n return (string)(int)k", "2")]
  [InlineData("ints.items[0] = 7\n ints.items.Add(8)\n return (string)ints.items[0] + (string)ints.Pop()", "78")]
  [InlineData("int sum = 0\n foreach(int i in ints.items) { sum += i }\n return (string)sum", "3")]
  [InlineData("ints.last += 5\n return (string)ints.last", "7")]
  [InlineData("Stack<int> none = null\n none?.Push(1)\n return yes(none == null)", "y")]
  [InlineData("var fn = func() { ints.Push(9) }\n fn()\n return (string)ints.Pop()", "9")]
  [InlineData("Stack<[]int> s = new Stack<[]int>\n s.Push([1, 2])\n return (string)s.Pop()[1]", "2")]
  [InlineData("var s = new Stack<func int()>\n s.Push(func int() { return 4 })\n return (string)s.Pop()()", "4")]
  //created by the class itself
  [InlineData("var c = ints.Clone()\n c.Push(5)\n any x = c\n return (string)c.Count() + (string)ints.Count() + yes(x is Stack<int>) + yes(x is Stack<string>)", "32yn")]
  [InlineData("any x = ints.Clone().Clone()\n return yes(x is Stack<int>)", "y")]
  [InlineData("var c = ints.Filter(func bool(int i) { return i > 1 })\n any x = c\n return (string)c.Count() + (string)c.Pop() + yes(x is Stack<int>)", "12y")]
  [InlineData("var e = new Stack<string>\n var c = e.Clone()\n return \"[\" + c.last + \"]\"", "[]")]
  [InlineData("var c = ints.Split()\n any x = c\n any y = c.last\n return (string)c.Count() + yes(x is Stack<Stack<int>>) + yes(y is Stack<int>) + (string)c.Pop().Pop()", "2yy2")]
  [InlineData("var p = ints.Named(\"a\")\n any x = p\n return p.key + (string)p.val + yes(x is Pair<string, int>)", "a2y")]
  [InlineData("var p = ints.Stacks().Get()\n p.Push(4)\n any x = p\n return (string)p.Pop() + yes(x is Stack<int>)", "4y")]
  [InlineData("var p = new Pools<Counted>\n any x = p.Make()\n return (string)p.Make().Get().n + yes(x is Pool<Counted>)", "7y")]
  [InlineData("var p = new Pools<Counted>\n any x = p.Deep().Get()\n return (string)p.Me().Deep().Get().Get().n + yes(x is Pool<Counted>)", "7y")]
  [InlineData("var all = ints.Pack()\n any x = all\n any y = all[1]\n return (string)all.Count + yes(x is []Stack<int>) + yes(y is Stack<int>)", "3yy")]
  //created by a generic function
  [InlineData("var s = to_stack([\"a\", \"b\"])\n any x = s\n return s.Pop() + yes(x is Stack<string>) + yes(x is Stack<int>)", "byn")]
  [InlineData("any x = to_stack2([1.5])\n return yes(x is Stack<float>)", "y")]
  [InlineData("var p = flip(1, \"a\")\n any x = p\n return p.key + (string)p.val + yes(x is Pair<string, int>)", "a1y")]
  [InlineData("var p = flip2(1, \"a\")\n any x = p\n return (string)p.key + p.val + yes(x is Pair<int, string>)", "1ay")]
  [InlineData("var s = wrap(3)\n any x = s\n any y = s.last\n return yes(x is Stack<Stack<int>>) + yes(y is Stack<int>) + (string)s.Pop().Pop()", "yy3")]
  [InlineData("any x = pool_of(1).Get()\n return yes(x is Stack<int>)", "y")]
  [InlineData("any x = made(\"a\")\n return yes(x is Stack<string>)", "y")]
  [InlineData("var s = rec(4, 3)\n any x = s\n return (string)s.Pop() + yes(x is Stack<int>)", "4y")]
  [InlineData("Outer<Orc, int> o = {val: 6}\n any x = o.Make()\n any y = o.Pairs()\n return (string)o.Make().Pop() + yes(x is Stack<int>) + yes(y is Stack<Pair<int, Orc>>)", "6yy")]
  //generic functions
  [InlineData("return (string)pop(ints)", "2")]
  [InlineData("return (string)pop2(ints)", "2")]
  [InlineData("return (string)pop2(new Stack<int> {items: [9]})", "9")]
  public void TestGenericClass(string code, string result)
  {
    var vm = MakeVM(Stack + code + "\n}");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("ints.Push(\"a\")", "incompatible types: 'int' and 'string'")]
  [InlineData("string s = ints.Pop()", "incompatible types: 'string' and 'int'")]
  [InlineData("ints.items = [\"a\"]", "incompatible types: 'int' and 'string'")]
  [InlineData("ints.last = \"a\"", "incompatible types: 'int' and 'string'")]
  [InlineData("Stack<string> s = ints", "incompatible types: 'Stack<string>' and 'Stack<int>'")]
  [InlineData("Stack<IUnit> s = new Stack<Orc>", "incompatible types: 'Stack<IUnit>' and 'Stack<Orc>'")]
  [InlineData("ints.PushAll(new Stack<string>)", "incompatible types: 'Stack<int>' and 'Stack<string>'")]
  [InlineData("var s = new Stack<int> {items: [\"a\"]}", "incompatible types: 'int' and 'string'")]
  [InlineData("var p = new Pair<int, string>(\"a\", 1)", "incompatible types: 'int' and 'string'")]
  [InlineData("Stack s = null", "class 'Stack' needs 1 type argument(s): 'Stack<..>'")]
  [InlineData("var s = new Stack", "class 'Stack' needs 1 type argument(s): 'Stack<..>'")]
  [InlineData("Stack<int, int> s = null", "class 'Stack' has 1 type parameter(s), got 2")]
  [InlineData("Orc<int> s = null", "'Orc' is not a generic class")]
  [InlineData("Stack<Foo> s = null", "type 'Foo' not found")]
  [InlineData("Max<string> m = null", "type 'string' doesn't satisfy 'T : comparable' of 'Max'")]
  [InlineData("Names<Counted> m = null", "type 'Counted' doesn't satisfy 'T : IUnit' of 'Names'")]
  [InlineData("var p = new Pool<int>", "type 'int' doesn't satisfy 'T : new' of 'Pool'")]
  [InlineData("ints.items.Add(\"a\")", "incompatible types: 'int' and 'string'")]
  [InlineData("var e = new Event<int>\n e.Add(func bool(string s) { return true })", "incompatible types")]
  [InlineData("int i = ints?.Pop()", "'?.' is only allowed in a call statement")]
  [InlineData("[Stack]int m = null", "class 'Stack' needs 1 type argument(s)")]
  [InlineData("ints.Push<int>(1)", "'Push' is not a generic function")]
  [InlineData("int i = 16 > > 2", "unexpected space in '>>'")]
  public void TestErrorsInUsage(string code, string error)
  {
    AssertError<Exception>(() => Compile(Stack + code + "\n return \"\"\n}"), error);
  }

  [Theory]
  [InlineData("class A<T> { static int n }", "static members of generic classes are not supported")]
  [InlineData("class A<T> { static func foo() {} }", "static members of generic classes are not supported")]
  [InlineData("class A<T> { func foo<K>(K k) {} }", "generic methods are not supported")]
  [InlineData("class B {}\n class A<T> : B {}", "inheritance of generic classes is not supported")]
  [InlineData("class B<T> {}\n class A : B {}", "inheritance of generic classes is not supported")]
  [InlineData("class A<T, T> {}", "already defined type parameter 'T'")]
  [InlineData("class A<T : Foo> {}", "unknown constraint 'Foo'")]
  [InlineData("class A<T> { func T foo() { return new T } }", "can't create an instance of type parameter 'T'")]
  [InlineData("class A<T> { func bool foo(T a, T b) { return a > b } }", "operator '>' cannot be applied")]
  [InlineData("class A<T : comparable> {}\n class B<T> { A<T> a }", "type 'T' doesn't satisfy 'T : comparable' of 'A'")]
  [InlineData("interface IFoo { func int foo() }\n class A<T> : IFoo {}", "doesn't implement interface 'IFoo'")]
  [InlineData("class A<T> {}\n func T foo(A<T> a) {}", "type 'T' not found")]
  public void TestErrorsInDeclaration(string code, string error)
  {
    AssertError<Exception>(() => Compile(code), error);
  }

  [Fact]
  public void TestClassRefersToItself()
  {
    var vm = MakeVM(@"
    class Node<T> {
      T val
      Node<T> next
      Node<Node<T>> deep
      func Node<T> Last() {
        Node<T> n = this
        while(n.next != null) {
          n = n.next
        }
        return n
      }
    }

    func int test() {
      Node<int> n = {val: 1, next: {val: 2, next: {val: 3}}}
      return n.Last().val
    }
    ");
    Assert.Equal(3, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  [Fact]
  public void TestTypeParamsOfTheSameNameAreNotMixed()
  {
    var vm = MakeVM(@"
    func int count<T>([]T arr) { return arr.Count }

    func T max<T : comparable>([]T arr) {
      T res = arr[0]
      foreach(T it in arr) {
        if(it > res) {
          res = it
        }
      }
      return res
    }

    class Arr<T : comparable> {
      []T arr
      func T Max() { return max(this.arr) }
    }

    func int test() {
      Arr<int> a = {arr: [1, 5, 2]}
      return a.Max() + count(a.arr)
    }
    ");
    Assert.Equal(8, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
    AssertError<Exception>(() => Compile(@"
    func int count<T>([]T arr) { return arr.Count }
    func T max<T : comparable>([]T arr) { return arr[0] }
    func test() { max([""a""]) }"), "doesn't satisfy 'T : comparable'");
    AssertError<Exception>(() => Compile(@"
    func int count<T>([]T arr) { return arr.Count }
    func T max<T : comparable>([]T arr) { return arr[0] }
    func test() { []string s = []
      max(s) }"), "doesn't satisfy 'T : comparable'");
  }

  [Fact]
  public void TestCoroAndVirtualMethods()
  {
    var vm = MakeVM(@"
    coro func Task<T> later<T>(T v) {
      yield()
      return new Task<T> {res: v}
    }

    class Task<T> {
      T res
      coro func T Wait() {
        yield()
        return this.res
      }
      coro func []T WaitAll() {
        yield()
        return [this.res]
      }
      virtual func T Get() { return this.res }
    }

    coro func bool test() {
      Task<int> t = {res: 5}
      any all = yield t.WaitAll()
      any made = yield later(""a"")
      return made is Task<string> && yield t.Wait() + t.Get() == 10 && all is []int
    }
    ");
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  const string Lib = @"
    namespace col {
      interface INamed {
        func string Name()
      }

      class Item : INamed {
        int id
        func string Name() { return ""i"" + (string)this.id }
      }

      class Bag<T : INamed> : INamed {
        []T items
        T last
        func Bag() { this.items = [] }
        func Bag<T> Add(T v) {
          this.items.Add(v)
          this.last = v
          return this
        }
        func Bag<T> Copy() {
          var res = new Bag<T>
          return res.Add(this.last)
        }
        func string Name() { return this.last.Name() }
      }

      func Bag<T> bag_of<T : INamed>(T v) {
        var res = new Bag<T>
        return res.Add(v)
      }

      func bool is_a<A, B>(any a) { return a is A && !(a is B) }

      func bool is_bag<T : INamed>(any a, T like) {
        return a is Bag<T> && like is T && typeof(Bag<T>) == typeof(Bag<Item>)
      }

      class Box<T : new> {
        T val
        func T Fill() {
          this.val = new T
          return this.val
        }
      }
    }
    ";

  const string Checks = @"
    interface IUnit { func string Name() }
    class Unit { string name }
    class Orc : Unit, IUnit { func string Name() { return this.name } }
    enum Kind { A = 1 B = 2 }

    class Box<K, T> {
      T val
      func bool Has(any a) { return a is T }
      func bool Same(any a) { return a is Box<K, T> }
      func bool Flipped(any a) { return a is Box<T, K> }
      func T Cast(any a) { return (T)a }
      func bool InLambda(any a) {
        var fn = func bool() { return a is T && !(a is K) }
        return fn()
      }
      func bool Type() { return typeof(T) == typeof(int) }
    }

    func []T only<T>([]any items) {
      []T res = []
      foreach(any it in items) {
        if(it is T) {
          res.Add((T)it)
        }
      }
      return res
    }

    func []T only2<T>([]any items) {
      []T res = []
      foreach(any it in items) {
        if(it is T t) {
          res.Add(t)
        }
      }
      return res
    }

    //T isn't in the signature
    func bool has<T>([]any items) {
      foreach(any it in items) {
        if(it is T) {
          return true
        }
      }
      return false
    }
    func bool has2<A, B>([]any items) { return has<A>(items) && has<B>(items) }
    func bool first_is<A, B, C>(any a, B b) { return a is A && !(a is C) }
    func bool swapped<A, C, B>(any a, B b) { return first_is<C, B, A>(a, b) }
    func bool deep<T>(any a, int n) { return n == 0 ? a is T : deep<T>(a, n - 1) }
    func int made<T : new>() {
      any a = new T
      return a is T ? 1 : 0
    }
    func bool no_args<T>() { return typeof(T) == typeof(int) }
    func T cast<T>(any a, T def) { return (T)a }
    func T as_t<T>(any a, T def) { return a as T }
    func bool is_t<T>(any a, T def) { return a is T }
    func bool is_arr<T>(any a, T def) { return a is []T }
    func bool is_map<T>(any a, T def) { return a is [string]T }
    func bool is_box<T>(any a, T def) { return a is Box<string, T> }
    //T is at different positions
    func bool is_a<T, B>(any a, T t, B b) { return a is T && a is []T == false }
    func bool is_b<B, T>(any a, B b, T t) { return a is T && a is []T == false }
    func bool both<A, B>(any a, A x, B y) { return is_b(a, y, x) && is_t(a, x) && !is_a(a, y, x) }
    func string kind<T>(T v) {
      if(typeof(T) == typeof(int)) { return ""int"" }
      if(typeof(T) == typeof([]int)) { return ""ints"" }
      return ""other""
    }
    func bool is_unit<T : IUnit>(IUnit u, T like) { return u is T && ((T)u).Name() == ""o"" }

    func bool arr<T>(T v) {
      []T res = [v]
      any a = res
      return a is []T
    }
    func bool new_arr<T>(T v) {
      any a = new []T
      any b = new []T [v]
      return a is []T && b is []T
    }
    func bool map<T>(T v) {
      [string]T res = [[""a"", v]]
      any a = res
      any b = new [T]int
      return a is [string]T && b is [T]int
    }
    func bool in_lambda<T>(T v) {
      any a = func []T() { return [v] }()
      return a is []T
    }
    func bool def_arg<T>(T v, []T arr = []) {
      any a = arr
      return a is []T
    }
    func bool vargs<T>(...[]T vs) {
      any a = vs
      return a is []T
    }
    func bool infer<T>([]T vs) {
      any a = vs
      return a is []T
    }
    func bool pass<T>(T v) { return vargs(v, v) && infer([v]) }
    func T make<T : new>() { return new T }
    func bool make_arr<T>(T v) {
      any a = make<[]T>()
      return a is []T
    }
    func []float widen<T>(T v, []float to) {
      []T res = [v]
      any a = res
      if(a is []float fs) {
        fs.Add(1)
        return fs
      }
      return to
    }
    func wrong<T>(T v) {
      []T res = [v]
      []any a = res
      a.Add(""s"")
    }
    class Holder<T> {
      []T items
      [string]T named
      func bool Fill(T v) {
        this.items = [v]
        this.named = [[""a"", v]]
        any a = this.items
        any b = this.named
        return a is []T && b is [string]T
      }
      func bool Lit(T v) {
        Holder<T> h = {items: [v], named: []}
        any a = h.items
        any b = h.named
        return a is []T && b is [string]T
      }
    }

    func string yes(bool b) { return b ? ""y"" : ""n"" }

    func string test() {
      Orc orc = {name: ""o""}
      Unit unit = {name: ""u""}
      []any mix = [1, orc, ""s"", unit, 2, null]
    ";

  [Theory]
  [InlineData("return (string)only<int>(mix).Count + (string)only<Orc>(mix).Count + (string)only<Unit>(mix).Count + (string)only<string>(mix).Count", "2121")]
  [InlineData("return (string)only2<int>(mix).Count + (string)only2<Orc>(mix).Count + (string)only2<Unit>(mix).Count + (string)only2<string>(mix).Count", "2121")]
  [InlineData("return (string)only<int>(mix)[1] + only<Unit>(mix)[0].name", "2o")]
  [InlineData("any a = only<Orc>(mix)\n return yes(a is []Orc)", "y")]
  [InlineData("return cast(orc, unit).name + (string)cast(1.5, 1) + (string)(int)cast(2, Kind.A)", "o12")]
  [InlineData("return yes(as_t(unit, orc) == null) + yes(as_t(orc, unit) == null)", "yn")]
  [InlineData("return yes(is_t(1, 2)) + yes(is_t(\"a\", 2)) + yes(is_t(null, orc)) + yes(is_t(orc, unit)) + yes(is_t(unit, orc))", "ynnyn")]
  [InlineData("[]int ints = [1]\n return yes(is_arr(ints, 1)) + yes(is_arr(ints, \"a\"))", "yn")]
  [InlineData("[string]int m = []\n return yes(is_map(m, 1)) + yes(is_map(m, \"a\"))", "yn")]
  [InlineData("any b = new Box<string, int>\n return yes(is_box(b, 1)) + yes(is_box(b, orc))", "yn")]
  [InlineData("return yes(is_a(1, 2, \"a\")) + yes(is_b(1, \"a\", 2)) + yes(is_a(1, \"a\", 2)) + yes(is_b(1, 2, \"a\")) + yes(both(1, 2, \"a\"))", "yynny")]
  [InlineData("[]int ints = [1]\n return kind(1) + kind(ints) + kind(\"a\")", "intintsother")]
  [InlineData("return yes(is_unit(orc, orc))", "y")]
  [InlineData("return yes(has<Orc>(mix)) + yes(has<Kind>(mix)) + yes(has<[]int>(mix)) + yes(has<[]int>([mix, only<int>(mix)]))", "ynny")]
  [InlineData("return yes(has2<Orc, int>(mix)) + yes(has2<int, []int>(mix)) + yes(first_is<int, int, string>(1, 2)) + yes(swapped<string, int, int>(1, 2)) + yes(swapped<int, string, int>(1, 2))", "ynyyn")]
  [InlineData("return yes(deep<int>(1, 3)) + yes(deep<string>(1, 3)) + (string)made<Orc>() + yes(no_args<int>()) + yes(no_args<string>())", "yn1yn")]
  //created arrays and maps
  [InlineData("return yes(arr(1)) + yes(arr(orc)) + yes(new_arr(1)) + yes(new_arr(\"a\")) + yes(map(1)) + yes(map(orc))", "yyyyyy")]
  [InlineData("return yes(in_lambda(1)) + yes(def_arg(1)) + yes(vargs(1, 2)) + yes(infer([1])) + yes(pass(1)) + yes(make_arr(1))", "yyyyyy")]
  [InlineData("var f = widen(2.5, [])\n return (string)f.Count + (string)f[0] + (string)f[1] + (string)widen(1, []).Count", "22.510")]
  [InlineData("var h = new Holder<int>\n var ok = h.Fill(1) && h.Lit(2)\n any a = h.items\n any b = h.named\n return yes(ok) + yes(a is []int) + yes(b is [string]int)", "yyy")]
  //in a class
  [InlineData("var b = new Box<string, int>\n return yes(b.Has(1)) + yes(b.Has(\"a\")) + yes(b.InLambda(1)) + yes(b.InLambda(\"a\")) + yes(b.Type())", "ynyny")]
  [InlineData("var b = new Box<string, int>\n return yes(b.Same(b)) + yes(b.Flipped(b)) + yes(b.Flipped(new Box<int, string>)) + (string)b.Cast(4)", "yny4")]
  public void TestTypeChecks(string code, string result)
  {
    var vm = MakeVM(Checks + code + "\n}");
    Assert.Equal(result, Execute(vm, "test").Stack.Pop().str);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("cast(unit, orc)", "can't be cast to 'Orc'")]
  [InlineData("cast(unit, 1)", "can't be cast to 'int'")]
  [InlineData("func int() { wrong(1)\n return 1 }()", "'string' can't be stored in '[]int'")]
  [InlineData("(new Box<int, Orc>).Cast(unit)", "can't be cast to 'Orc'")]
  public void TestInvalidCast(string code, string error)
  {
    var vm = MakeVM(Checks + "var r = " + code + "\n return \"\"\n}");
    AssertError<Exception>(() => Execute(vm, "test"), error);
  }

  [Fact]
  public void TestTypeChecksOfNativeClass()
  {
    var ts_fn = new Action<Types>((ts) => { BindColorAlpha(ts); });
    var vm = MakeVM(@"
    func T cast<T>(Color c, T def) { return (T)(any)c }
    func T as_t<T>(Color c, T def) { return c as T }
    func float test() {
      Color c = new ColorAlpha
      ColorAlpha def = null
      cast(c, def).a = 2
      return as_t(c, def).a + (as_t(new Color, def) == null ? 10 : 0)
    }
    ", ts_fn);
    Assert.Equal(12, Execute(vm, "test").Stack.Pop().num);
    CommonChecks(vm);
  }

  static readonly Dictionary<string, string> Files = new Dictionary<string, string>()
  {
    { "lib.bhl", Lib },
    { "make.bhl", @"
      import ""lib""
      func col.Bag<col.Item> make_bag() {
        var b = new col.Bag<col.Item>
        return b.Add({id: 1})
      }
      func any make_box() {
        var b = new col.Box<col.Item>
        b.Fill().id = 5
        return b
      }"
    },
    { "main.bhl", @"
      import ""lib""
      import ""make""
      class Item {}
      func bool test() {
        col.Bag<col.Item> bag = make_bag()
        bag.Add({id: 3})
        any a = bag
        any box = make_box()
        col.INamed named = bag
        any copy = bag.Copy()
        any made = col.bag_of(bag.last)
        if(!col.is_a<col.Bag<col.Item>, Item>(a) || !col.is_bag<col.Item>(a, bag.last) || col.is_bag<col.Item>(box, bag.last)) {
          return false
        }
        return a is col.Bag<col.Item> &&
          copy is col.Bag<col.Item> &&
          made is col.Bag<col.Item> &&
          !(a is col.Box<col.Item>) &&
          box is col.Box<col.Item> &&
          !(box is col.Box<Item>) &&
          ((col.Box<col.Item>)box).val.id == 5 &&
          named.Name() == ""i3"" && bag.items.Count == 2 &&
          typeof(col.Bag<col.Item>) == typeof(col.Bag<col.Item>)
      }"
    },
  };

  [Fact]
  public async Task TestSameTypeInSeveralFiles()
  {
    var vm = await MakeVM(Files);
    vm.LoadModule("main");
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Theory]
  [InlineData("main.bhl")]
  [InlineData("make.bhl")]
  [InlineData("lib.bhl")]
  public async Task TestSameTypeWithCachedFiles(string changed)
  {
    var src = Files;
    var files = MakeFiles(src);
    await CompileFiles(new CompilationExecutor(), MakeCompileConf(files, use_cache: true));

    var path = files.Find(f => f.EndsWith(changed));
    File.WriteAllText(path, src[changed] + "\nfunc extra() {}\n");
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(1));

    var ts = new Types();
    var vm = new VM(ts, new ModuleLoader(ts, await CompileFiles(new CompilationExecutor(), MakeCompileConf(files, use_cache: true))));
    vm.LoadModule("main");
    Assert.True(Execute(vm, "test").Stack.Pop().bval);
    CommonChecks(vm);
  }

  [Fact]
  public async Task TestConstraintIsCheckedInOtherFiles()
  {
    var files = new Dictionary<string, string>(Files);
    files["main.bhl"] = "import \"lib\"\n class Foo {}\n class Bar { col.Bag<Foo> bag }";
    await AssertErrorAsync<Exception>(() => CompileFiles(files), "type 'Foo' doesn't satisfy 'T : col.INamed' of 'Bag'");
  }

  [Fact]
  public void TestReload()
  {
    var ts = new Types();
    string Src(string extra, int mul) => @"
    class Item { int id }
    class Box<T> {
      " + extra + @"
      T val
      []T all
      func int Mul(int v) { return v * " + mul + @" }
    }
    func Box<int> make() { return new Box<int> {val: 5, all: [1, 2]} }
    func Box<Item> make2() { return new Box<Item> {val: {id: 3}} }
    func int val(Box<int> b) { return b.Mul(b.val) + b.all.Count }
    func bool is_int(any b) { return b is Box<int> }
    func bool is_item(any b) { return b is Box<Item> }
    ";
    var vm = new VM(ts);
    vm.LoadModule(new Module(CompileModule(Src("", 1), ts)));
    var box = Execute(vm, "make").Stack.Pop();
    var box2 = Execute(vm, "make2").Stack.Pop();
    Assert.Equal(7, ExecuteWith(vm, "val", box).num);

    vm.Reload(new Module(CompileModule(Src("string added", 10), ts)));
    vm.MigrateInstance(ref box);
    vm.MigrateInstance(ref box2);

    Assert.Equal(52, ExecuteWith(vm, "val", box).num);
    Assert.True(ExecuteWith(vm, "is_int", box).bval);
    Assert.False(ExecuteWith(vm, "is_item", box).bval);
    Assert.True(ExecuteWith(vm, "is_item", box2).bval);

    box.ReleaseData();
    box2.ReleaseData();
    CommonChecks(vm);
  }

  ModuleDeclared CompileModule(string bhl, Types ts, string name = "test")
  {
    var proc = Parse(bhl, ts, throw_errors: true);
    var raw = new ModuleCompiler(proc.result).Compile();
    raw.name = name;

    var ms = new MemoryStream();
    raw.ToStream(ms);
    return ModuleDeclared.FromStream(ts, new MemoryStream(ms.GetBuffer()));
  }

  Val ExecuteWith(VM vm, string func, Val arg)
  {
    arg.RetainData();
    return Execute(vm, func, arg).Stack.Pop();
  }
}
