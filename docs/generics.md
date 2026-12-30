# Generics

A generic function or class works with any type and stays type checked. The type parameters go in `<..>` after
the name:

```bhl
func []T Filter<T>([]T arr, func bool(T) pred) {
    []T res = []
    foreach(T it in arr) {
        if(pred(it)) {
            res.Add(it)
        }
    }
    return res
}

// all items with the smallest key
func []T AllMinBy<T>([]T arr, func int(T) key) {
    []T res = []
    int min = 0
    foreach(T it in arr) {
        int k = key(it)
        if(res.Count == 0 || k < min) {
            min = k
            res = []
        }
        if(k == min) {
            res.Add(it)
        }
    }
    return res
}
```

```bhl
[]int nums = [5, 8, 3, 8]
var big = Filter(nums, func bool(int n) { return n > 4 })     // []int

[]string words = ["bb", "a", "c"]
var shortest = AllMinBy(words, func int(string s) { return s.Count }) // ["a", "c"]
```

## Calling a generic function

Usually the types are inferred from the arguments. If they can't be, or another type is needed, write them:

```bhl
func T Last<T>([]T arr) {
    return arr[arr.Count - 1]
}

func bool Has<T>([]any items) {
    foreach(any it in items) {
        if(it is T) {
            return true
        }
    }
    return false
}
```

```bhl
var a = Last([1, 2])          // int
var b = Last([1, 2.5])        // float: a later item can widen the type
var c = Last<float>([1, 2])   // float

[]any items = [1, "foo"]
bool has = Has<string>(items) // nothing to infer T from, it has to be written
```

Either all the types are written or none of them.

`T` can't be inferred from:

- an empty array: `Last([])`
- `{..}` alone: `Last([{name: "a"}])`. It works if another item or argument has told the type
- a map literal
- the variable the result is assigned to: `[]float a = Filter([1, 2], ..)` is an error, `Filter<float>(..)` is needed

`T` inside another type has to match exactly: a `[]Orc` isn't accepted where `[]Unit` is needed, even if `Orc`
extends `Unit`.

## Generic classes

```bhl
class Stack<T> {
    []T items

    func Stack() {
        this.items = []
    }

    func Push(T item) {
        this.items.Add(item)
    }

    func T Pop() {
        T item = this.items[this.items.Count - 1]
        this.items.RemoveAt(this.items.Count - 1)
        return item
    }

    func Stack<T> Clone() {
        var res = new Stack<T>
        foreach(T item in this.items) {
            res.Push(item)
        }
        return res
    }
}

func Stack<T> ToStack<T>([]T arr) {
    var res = new Stack<T>
    foreach(T it in arr) {
        res.Push(it)
    }
    return res
}
```

```bhl
var ints = new Stack<int>
ints.Push(1)
ints.Push(2)
int top = ints.Pop()                   // no cast needed

Stack<string> names = ToStack(["a", "b"])
```

The types of a class are always written: `new Stack<int>`, not `new Stack`.

`Stack<int>` and `Stack<string>` are different types, one can't be assigned to the other.

A generic class can implement ordinary interfaces.

## Constraints

By default little can be done with a `T`: it can be stored, passed, compared with `==` and checked with `is`. A constraint
allows more. A type parameter can have one of them:

| Constraint | What it allows | Accepted types |
|---|---|---|
| `T : comparable` | `<`, `>`, `<=`, `>=` | `int` and `float`, not strings or enums |
| `T : new` | `new T` | classes which can be created without arguments, arrays and maps |
| `T : IFoo` | methods of the interface | `IFoo` and what implements it |

```bhl
interface INamed {
    func string Name()
}

class Orc : INamed {
    int hp
    func string Name() {
        return "orc"
    }
}

func T Max<T : comparable>(T a, T b) {
    return a > b ? a : b
}

func string Names<T : INamed>([]T items) {
    string res = ""
    foreach(T it in items) {
        res += it.Name() + " "
    }
    return res
}

func []T Fill<T : new>(int num) {
    []T res = []
    for(int i = 0; i < num; i++) {
        res.Add(new T)
    }
    return res
}
```

```bhl
int max = Max(3, 7)
[]Orc orcs = Fill<Orc>(3)
string all = Names(orcs)
```

For anything else pass a function, as `Filter` above does.

## Types at runtime

The code of a generic function knows what `T` is, so `is T`, `as T`, `(T)x` and `typeof(T)` work, and so do
types made of it, e.g. `is []T` and `is Stack<T>`:

```bhl
func []T Only<T>([]any items) {
    []T res = []
    foreach(any it in items) {
        if(it is T t) {
            res.Add(t)
        }
    }
    return res
}
```

```bhl
[]any mixed = [1, "foo", 2]
[]int found = Only<int>(mixed) // [1, 2]

any s = new Stack<int>
bool y = s is Stack<int>       // true
bool n = s is Stack<string>    // false
```

`(T)x` does what the cast to the actual type does, see [Type Casting](type-casting.md). If `T` is a number, a failed
`as T` gives an empty value which can't be told from `0`: prefer `is T t`.

## `T` and null

A `T` can be compared with `null`. If `T` is a number, a `bool`, an enum or a native value type, it's never equal to `null`:

```bhl
func int CountSet<T>([]T arr) {
    int n = 0
    foreach(T it in arr) {
        if(it != null) {
            n++
        }
    }
    return n
}
```

`T : comparable` is always a number, comparing it with `null` is an error.

`T` can be an `int`, so `null` can't be assigned to it or returned as it, and a local variable of type `T` has to be
initialized. A function which may find nothing leaves the check to its caller:

```bhl
var found_big = Filter([1, 2], func bool(int i) { return i > 5 })
if(found_big.Count > 0) {
    int first_big = found_big[0]
}
```

## Performance

There's one copy of the code for all types. A generic function is about as fast as the same function written for one type,
it only gets a hidden argument with the actual types. What does cost is calling a function for every item, as `Filter` does:
in code which goes through a lot of items every frame a plain loop is faster.

## Limitations

- a generic class can't be extended, can't extend another class and has no static members
- its methods can't have type parameters of their own
- interfaces can't be generic
- a generic function can be called, but not stored in a variable or passed as an argument
- a lambda created in generic code isn't recognized by its exact type: `fn is func T()` is `false`
- a lambda which creates something of `T` in a method of a generic class holds `this`, even if `this` isn't written in it. If it's
  stored in the same object, the object is never freed. The same goes for `this.pool = new Pool<Stack<T>>` if `Pool` needs `T : new`
- calling a generic function from C# requires passing the hidden arguments, call it via an ordinary function instead
