# C# Bindings in BHL

BHL provides a system for exposing C# classes, functions, and fields to BHL scripts via `IUserBindings`.

## Entry point

Implement `IUserBindings` and register it with the `Types` instance:

```csharp
public class MyBindings : IUserBindings
{
  public void Register(Types types)
  {
    // define symbols here
  }
}

// attach to the VM
var types = new Types();
new MyBindings().Register(types);
var vm = new VM(types);
```

`new Origin()` records where the symbol is registered (the caller's file and line); go to definition of the LSP
jumps there. A generator passes the declaration it binds instead, `new Origin("/path/Script.cs", 42)`: the `.cs`
bindings reader keeps an explicit one.

## Binding free functions

Use `FuncSymbolNative`. The callback receives `VM.ExecState exec` — read arguments from `exec.stack` in reverse order (last argument is on top), and push the return value back:

```csharp
var fn = new FuncSymbolNative(new Origin(), "min", Types.Float,
    delegate(VM.ExecState exec, FuncArgsInfo args_info)
    {
        float b = (float)exec.stack.PopFast().num;
        float a = (float)exec.stack.PopFast().num;
        exec.stack.Push(Math.Min(a, b));
        return null; // return a Coroutine to make the function a coroutine
    },
    new FuncArgSymbol("a", Types.Float),
    new FuncArgSymbol("b", Types.Float)
);
types.ns.Define(fn);
```

```bhl
float result = min(10, 5) // returns 5
```

## Generic functions

A function gets type parameters as `TypeParamType[]` after its name. Each one has a name, its position and
optionally a constraint: `TypeParamType.COMPARABLE` or an interface, `types.T("IFoo")` (`T : new` is not
supported). Its types are made of them with the same helpers:

```csharp
var T = new TypeParamType("T", 0);
var arr_type = types.TArr(types.T(T));
var fn = new FuncSymbolNative(new Origin(), "Where", new[] { T }, arr_type,
    delegate(VM.ExecState exec, FuncArgsInfo args_info)
    {
        // Peek: what a function called needs stays on the stack until it's done
        var pred     = (VM.FuncPtr)exec.stack.Peek().obj;
        var arr      = exec.stack.Peek(2);
        var type     = (ArrayTypeSymbol)arr.type;
        // []T with the actual T, e.g. []int; the types are the first argument
        var res_type = (ArrayTypeSymbol)Generics.ResolveOwnType(exec.stack.Peek(3), arr_type.Get());

        Val res = default;
        res_type.ArrCreate(exec.vm, ref res);
        exec.stack.Push(res);

        for(int i = 0; i < type.ArrCount(arr); ++i)
        {
            var item = type.ArrGetAt(arr, i);
            exec.stack.Push(item);
            exec.stack.Push(item.Clone());
            exec.Call(pred, 1); // takes 1 argument, leaves the result
            if(exec.stack.Pop().bval)
                res_type.ArrAdd(res, item);
            exec.stack.Pop()._refc?.Release(); // item
        }

        exec.stack.Pop(); // res
        exec.stack.Pop()._refc?.Release(); // pred
        exec.stack.Pop()._refc?.Release(); // arr
        exec.stack.Pop(); // the types
        exec.stack.Push(res);
        return null;
    },
    new FuncArgSymbol("arr", arr_type),
    new FuncArgSymbol("pred", types.TFunc(Types.Bool, types.T(T)))
);
types.ns.Define(fn);
```

```bhl
[]int big = Where([1, 5, 9], func bool(int n) { return n > 3 }) // [5, 9]
```

- The callback gets one more argument, the first one: a `TupleType` with the actual types, `types[0].Get()`
  is the one of `T`. It must be popped as well.
- One callback serves all types, values are the usual `Val`.
- `exec.Call` calls a script function right away. It can't be a coroutine.
- `FuncAttrib` and the number of default arguments go between the type parameters and the callback, as for any
  other function: `new[] { T }, FuncAttrib.Coro, Types.Void, 0, callback, …`.

See [Generics](generics.md) for how scripts call them.

## Binding classes

```csharp
var cl = new ClassSymbolNative(new Origin(), "Color", null,
    // constructor — called when BHL code does: new Color
    delegate(VM.ExecState exec, ref Val v, IType type)
    {
        v.SetObj(new Color(), type);
    }
);
types.ns.Define(cl);
cl.Setup();
```

### Fields

```csharp
cl.Define(new FieldSymbol(new Origin(), "r", Types.Float,
    // getter
    delegate(VM.ExecState exec, Val ctx, ref Val v, FieldSymbol fld)
    {
        v.SetFlt(((Color)ctx.obj).r);
    },
    // setter
    delegate(VM.ExecState exec, ref Val ctx, Val nv, FieldSymbol fld)
    {
        ((Color)ctx.obj).r = (float)nv.num;
    }
));
```

The value a getter gives is the caller's. A getter which gives a refcounted object somebody else
holds (a field of the native object) retains it: `v.SetObj(obj, type); v._refc?.Retain();`. One
which makes a value, e.g. a pooled holder (`ValHolder<T>.NewVal(type, value)`), gives it as it is.
The setter doesn't own `nv`: it retains what it keeps.

### Instance methods

Instance methods are `FuncSymbolNative` members of the class. Access `self` via `exec.GetSelfRef()`:

```csharp
cl.Define(new FuncSymbolNative(new Origin(), "Lerp", Types.Void,
    delegate(VM.ExecState exec, FuncArgsInfo args_info)
    {
        ref var self = ref exec.GetSelfRef(); // must be called first
        var color    = (Color)self.obj;
        float t      = (float)exec.stack.PopFast().num;
        exec.stack.Pop(); // pop self
        color.r *= t;
        color.g *= t;
        return null;
    },
    new FuncArgSymbol("t", Types.Float)
));
```

### Constructors with arguments

`new Color` and `Color c = {}` only need the creator delegate. To accept arguments, as in
`new Color(1, 0.5)`, add constructors with `DefineCtor`. The creator still runs first, then the
constructor picked by the arguments: it pops them and leaves the instance on the stack.

```csharp
cl.DefineCtor(
    delegate(VM.ExecState exec, FuncArgsInfo args_info)
    {
        float g   = (float)exec.stack.PopFast().num; // arguments are popped in reverse order
        float r   = (float)exec.stack.PopFast().num;
        var color = (Color)exec.stack.Peek().obj;    // the instance stays on the stack
        color.r = r;
        color.g = g;
        return null;
    },
    new FuncArgSymbol("r", Types.Float),
    new FuncArgSymbol("g", Types.Float)
);
```

Several constructors may be defined as long as their arguments differ. Once a class has any,
`new Color` without arguments needs one that takes none, the same as for a
[script class](oop.md#constructors).

### Static methods

Static methods do not access `self`:

```csharp
cl.Define(new FuncSymbolNative(new Origin(), "White", FuncAttrib.Static, Types.Float, 0,
    delegate(VM.ExecState exec, FuncArgsInfo args_info)
    {
        exec.stack.Push(Val.NewObj(exec.vm, new Color(1, 1, 1), cl));
        return null;
    }
));
```

## Reference counting

A `Val` may hold a refcounted object (`IRefcounted`: a BHL array, a map, a function pointer, a pooled
holder). Scripts never see it; a binding follows these rules:

- **`Val.NewObj` and `SetObj` take over a reference.** They record the object and don't retain it:
  a new object comes with one reference, which becomes the value's. To give out an object
  somebody else holds, retain it: `v.SetObj(obj, type); v._refc?.Retain();`. `Clone()` is a copy
  with a reference of its own. `SetObjNoRefc` is for an object which isn't counted.
- **What is on the stack is owned.** A native function releases the arguments it pops
  (`arg._refc?.Release()`) and pushes results it owns.
- **A read gives an owned value**: `ArrGetAt`, `MapTryGet`, `MapEnumeratorCurrent`, a field
  getter, `native2val`. The caller releases it.
- **A write borrows**: `ArrSetAt`, `ArrAdd`, `MapSet`, a field setter keep a reference of their
  own, the caller releases the one it has.
- **`ValList` and `ValMap` used directly take over what is put in** (`Add`, `Insert`) and give a
  look at what they hold (the indexer's get, `TryGetValue`): `Clone()` a value to keep it. To
  assign a slot use `ReplaceAt`: it retains the new value and releases the one it replaces. The
  indexer's set is a raw write which retains and releases nothing, for moving the values a
  container already holds (a swap, a sort). A copy between containers (`AddRange`, `CopyFrom`,
  `CopyTo`) retains.

## Native lists

A script array `[]T` is one of two things at runtime: a BHL array (`ValList`) or a C# list
(`IList<T>`) behind a native list type, `NativeListTypeSymbol.DefineOnce<T>(types.ns, "List_T",
val2native, native2val, types.T("T"))`. A script doesn't see the difference, so each way across
the boundary has a rule:

- **Out of C# is live.** A list a function returns or a field getter gives
  (`list_type.SetList(ref val, list)`) is the C# list itself: a script which adds to it or sets
  an item changes the C# object. An item it reads is converted by `native2val`, which gives
  a value the caller owns: if the value tracks a refcounted item (`Val.NewObj`, `SetObj`), the
  converter retains it, the list keeps the reference it has.
- **Into C# storage is a copy.** A field setter copies the array into a new list
  (`list_type.CopyTo(val, ref field)`): the list the field had is left as it was, and what the
  script does to its array afterwards doesn't reach the field. The one exception is a field
  kept as `IList<T>` which holds a list of a class other than `List<T>`: that list is updated
  in place.
- **An argument is borrowed for the call.** A BHL array is passed as a typed view of it,
  `ValList<T>.New(val_list, list_type, val.type)`, a C# list as it is. The function may read
  and write it during the call; the view is pooled and released after the call, so a function
  which keeps the list copies it.

## Native maps

A script map `[K]V` is likewise a BHL map (`ValMap`) or a C# dictionary (`IDictionary<K, V>`) behind
a native map type, `NativeMapTypeSymbol.DefineOnce<K, V>(types.ns, "Map_K_V", val2key, key2val,
val2native, native2val, types.T("K"), types.T("V"))`. The rules are the ones of a list:

- **Out of C# is live.** `map_type.SetMap(ref val, dict)` gives the script the C# dictionary
  itself. A key or a value it reads is converted by `key2val` and `native2val`, which give a
  value the caller owns.
- **Into C# storage is a copy.** `map_type.CopyTo(val, ref field)` gives the field a new
  dictionary. A field kept as `IDictionary<K, V>` which holds a dictionary of a class other than
  `Dictionary<K, V>` is refilled in place.
- **An argument is borrowed for the call.** A C# dictionary is passed as it is. There's no typed
  view of a BHL map: the bindings convert one to a new dictionary, so what the function writes
  to it doesn't reach the script.

`MapTypeSymbol.MapTryGet` and `MapEnumeratorCurrent` give values the caller owns.

## Coroutine functions

Return a `Coroutine` object from the callback to make a function a coroutine:

```csharp
var fn = new FuncSymbolNative(new Origin(), "WaitFrames", FuncAttrib.Coro, Types.Void, 0,
    delegate(VM.ExecState exec, FuncArgsInfo args_info)
    {
        int frames = (int)exec.stack.PopFast().num;
        return CoroutinePool.New<WaitFramesCoroutine>(exec.vm).Init(frames);
    },
    new FuncArgSymbol("n", Types.Int)
);
```

## Attributes

Scripts can tag declarations with `@name(args)` metadata which the host reads back from the
loaded symbols. An attribute is declared by the bindings, with the types of its arguments:

```csharp
ts.ns.Define(new AttrSymbol(new Origin(), "export"));
ts.ns.Define(new AttrSymbol(new Origin(), "range", ts.T("float"), ts.T("float")));
```

```bhl
class Unit {
  @export @range(0, 100)
  float hp

  @rpc("unit.hit")
  func Hit(int dmg) {}
}
```

Attributes go on classes, interfaces and their methods, enums, functions, fields and global
variables. Arguments must be constants: literals or enum values. An unknown attribute, a wrong
number of arguments or a wrong argument type is a compile error.

On the host side every symbol has `attrs`, which is `null` when it has none:

```csharp
foreach(var attr in symbol.attrs)
    Console.WriteLine(attr.name + " " + attr.args.Length); // args are Const: .num or .str
```

Attributes are stored in the compiled module together with the symbol they are on.

A compiled file also lists, for each module, the names of the attributes used in it, so the host
can tell which modules to look at without loading any of them:

```csharp
var loader = new ModuleLoader(types, stream);
var modules = new List<string>();
if(loader.TryFindModulesWithAttr("rpc", modules))
{
    // names of the modules with at least one '@rpc' symbol, in the order of the file
}
else
{
    // the file was compiled before v3.0.0-beta55 and has no such list: load every module
}
```

The name is the full one, as in `attr.name`: `export`, `ui.hint`. The list says which modules, not
which symbols: load a module and read `symbol.attrs` for those. Only a module's own symbols count:
a class inheriting a member with an attribute doesn't put its module on the list.

## Calling a script function found at runtime

`vm.Execute` and `vm.Start` trust the caller: the arguments are pushed as they are, whatever the
function declares. When the script decides which function is called - one found by an attribute
or named in a config - check the arguments first:

```csharp
var args = new StackList<Val>(Val.NewInt(1));
if(!fs.TryGetArgsInfo(args, out var args_info, out var error))
{
    // e.g: 'Foo' argument #1 is 'string', passed 'int': func void(string,int)
    Console.WriteLine(error);
    return;
}
vm.Execute(fs, args_info, args);
```

`TryGetArgsInfo` checks the number of the arguments and the type of each value, and `args_info`
it makes tells the function to use the default values of the trailing arguments which are not
passed; `vm.Execute(fs, args)` without it expects every argument, the ones with defaults included.
The types are checked the way a typed array checks an item written through `[]any`: any number
fits a numeric or a `bool` argument, an object must be of the class or implement the interface,
`null` fits any class and a value of `any` or without a type is not checked. `this` of a method is
not a part of `args`. The returned type and `coro` are not checked.

## Important rules

- Always call `cl.Setup()` after all fields and methods have been defined.
- Arguments are popped from `exec.stack` in **reverse order** (last argument first).
- Return `null` from a non-coroutine callback; return a `Coroutine` instance to suspend.
- Use `exec.stack.Push(value)` to return a value to the caller.
- Retain/release `Val` objects that are stored beyond the callback lifetime.

## Example BHL usage

```bhl
Color c = new Color
c.r = 0.5
c.Lerp(0.5)
Color white = Color.White()
```

For the full working example see `example/gameplay/bindings.cs`.

## Finding leaked objects

Script objects are reference-counted, so objects referring to each other in a cycle are never
released. The usual case is an object storing a callback that captures it:
`this.btn.on_click = this.OnClick`. To find such objects, build the runtime with the
`BHL_TRACK_LEAKS` define (the `bhl` tool and the tests have it, `bhl_runtime` doesn't), turn
tracking on right after creating the VM and ask for a report when the scripts are expected to
hold nothing. Without the define both calls do nothing:

```csharp
var vm = new VM(types, loader);
vm.TrackLeaks();
// ... run, stop the fibers, vm.UnloadModules() ...
string leaks = vm.DumpLeaks(); // empty if there are none
```

```
Leaked objects: 3
  Panel (refs 1) held by: func ptr game:11 (captured)
  Button (refs 1) held by: Panel.btn
  func ptr game:11 (refs 1) held by: Button.on_click
Cycle: Panel.btn -> Button.on_click -> func ptr game:11 (captured) -> Panel
```

`func ptr game:11` is a function pointer made in module `game` at line 11. An object that
nothing in the report holds is still referenced from a global, a running fiber or native code.

Keep the define and tracking for development builds: tracking keeps every created object
referenced, so memory of a leaked cycle, which .NET would otherwise collect, is never returned.

## Bytecode compiled against other bindings

A compiled file refers to native functions and to members of native classes by position, so it
only works with the bindings it was compiled against: the same functions and fields with the same
signatures and types, registered in the same order. The compiler
writes a fingerprint of them into the file (`Types.NativesFingerprint()`), and `ModuleLoader`
compares it with the one of its `Types`: register the bindings before making the loader. On a
mismatch it prints a warning and keeps going, or throws if asked to:

```csharp
var loader = new ModuleLoader(types, stream, strict_natives: true);
```

A file compiled before the fingerprint existed is not checked.

## Reading bindings sources without compiling them

`bindings_sources` of `bhl.proj` may list C# registration sources directly. Without
`bindings_dll` they are **read, not compiled**: the compiler and the LSP build the symbols from the
sources themselves, so editing them is picked up at once (the LSP watches them) and no .NET
build is needed. With `bindings_dll` set the sources are built into it as before.

```json
"bindings_sources" : ["../autobind/*.cs"]
```

The sources are seen as if compiled with `BHL_FRONT` defined, so native code goes into
`#if !BHL_FRONT` blocks. They are expected in a strict, generated shape, anything else is an
error naming the file and line:

- **Entry:** `Register(Types types)` of the class implementing `IUserBindings` — e.g. the
  project's runtime registration combining several generated modules, read as is — else the
  only `Register(Types types)` of the sources. Methods are called with plain positional
  arguments: unqualified within their class, `Class.Method(...)` (short or namespace-qualified)
  across classes. Overloads are not allowed.
- **Statements:** blocks, local variables (`var`, typed or `const`, always initialized), calls,
  and the one conditional `if(<scope>.Resolve(<name>) == null) <statement>` (defines a symbol
  shared by several modules once). No other control flow, no assignments, no lambdas.
- **Expressions:** literals, casts, `new` of bhl types (`FuncSymbolNative`, `ClassSymbolNative`,
  `FieldSymbol`, `EnumSymbolNative`…), arrays `new T[] { … }` and `new[] { … }`, `new List<T>() { … }`, the
  `types.T/TArr/TMap/TTuple/TFunc` helpers, members and methods of bhl objects, enum values
  and `|` of enum flags or integers.
- **Native lists:** `NativeListTypeSymbol.DefineOnce(types.ns, "List_X", types.T("X"))` defines
  the native list type of an array argument or result once, whichever bindings come first; its
  runtime counterpart `NativeListTypeSymbol.DefineOnce<X>(…)` with the conversions goes under
  `#if !BHL_FRONT`. Its origin is not the registration code.
- **Native code:** a local function or method name, an anonymous `delegate` or a lambda passed
  where a delegate is expected (a field getter, a class creator, a function's callback) means
  "there is native code": the symbol gets the front end's placeholder
  (`FieldSymbol.PendingGetter`, `ClassSymbolNative.PendingCreator`…), `null` means there is none.
  `typeof(X)` passed where a `System.Type` is expected is `null`. Native code is allowed only as
  such arguments and is never parsed further; local functions, constructors and fields of the
  classes are skipped.
- **Origin:** `new Origin()` points to the line of the registration code it's in.

`tests/cs_bindings/sample_bindings.cs` is a complete sample, read and compiled by the tests.


## Bindings sources of an included project

A `bhl.proj` pulled in through `includes` (a package's) may list its C# sources in
`bindings_sources`, relative to it: they join the including project's `bindings_sources`, read
together with them, with the one entry point (`IUserBindings`) of the project. That's for the
generated bindings of a package the project registers itself:

```json
// pkg/bhl.proj
{ "src_dirs" : ["./scripts"], "bindings_sources" : ["./Bind/Auto/*.cs"] }

// bhl.proj of the project, its register.cs calls the package's registration
{ "src_dirs" : ["./"], "bindings_sources" : ["./register.cs"], "includes" : ["./pkg/bhl.proj"] }
```

An included `bindings_dll` or `bindings_manual_build` is an error: a dll is the build output of
one project.
