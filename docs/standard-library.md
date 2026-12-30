# Standard Library

## :std

| Function | Description |
|---|---|
| `GetType(any o)` | Returns the `Type` object for any value |
| `Is(any o, Type t)` | Returns `true` if `o` is of type `t` |
| `NextTrue()` | Coroutine that yields once then returns `true` |
| `Sort<T : comparable>([]T arr)` | Sorts an array of numbers in place |
| `SortBy<T, K : comparable>([]T arr, func K(T) key)` | Sorts in place by a number `key` returns for an item, items with equal keys keep their order |
| `Filter<T>([]T arr, func bool(T) pred)` | Returns a new array with the items `pred` is `true` for |
| `AllMinBy<T, K : comparable>([]T arr, func K(T) key)` | Returns a new array with all the items having the smallest `key` |

```bhl
import ":std"

[]Unit alive = std.Filter(units, func bool(Unit u) { return u.hp > 0 })
[]Unit weakest = std.AllMinBy(alive, func int(Unit u) { return u.hp })
std.SortBy(alive, func int(Unit u) { return -u.hp })
```

The function passed is called right away and can't be a `coro` one. Adding or removing items of the array in it is
an error.

## :std:io

```bhl
import ":std:io"

std.io.Write("no newline")
std.io.WriteLine("with newline")
```

| Function | Description |
|---|---|
| `Write(string s)` | Write to console without newline |
| `WriteLine(string s)` | Write to console with newline |
