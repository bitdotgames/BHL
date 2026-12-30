# Changelog

All notable changes to the BHL Unity package are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [3.0.0-beta72]

### Fixed
- An interface inheriting from another one of the same namespace by its short name was "not a valid interface"
- With an interface of another file which inherits from a third one, a class or an interface wasn't accepted as
  that third one: "incompatible types"

## [3.0.0-beta71]

### Fixed
- Overloads of a function in the same module failed to compile in a build from files with
  "conflicts with an existing declaration"

## [3.0.0-beta70]

### Fixed
- `[]string.IndexOf` could miss an item and `==` of `any` values could be false for equal ones,
  depending on what was calculated before: leftovers on the stack were compared too

## [3.0.0-beta69]

### Changed
- The module format version is 7: a compiled module and a compile cache of an earlier one are refused
  and must be rebuilt
- One opcode calls a native function, `CallNative`, `CallGlobNative` is gone. A module lists the native
  functions it uses, finds them once when it's set up and calls them by an index in that list: a function
  of an imported native module costs the same as a global one
- A module using a native function at an index the bindings don't have fails to load, not at the call
- `Call` finds an imported function by a list as well, linked once when the module is set up, so
  `VM.RelinkImports` works for any importer. `CompileConf.indirect_calls` and `ModuleCompiler.indirect_calls`
  are gone: remove them
- `VM.RelinkImports` finds a function at another index too, and leaves the old one if the function is gone or
  has another number of arguments, defaults or returned values. It used to call whatever was at the old index
- A module may be reloaded before the import which has a function new to it: the function is linked by
  `VM.RelinkImports` once the import is reloaded, calling it before that is an error. An import with a changed
  class, interface or enum still goes first, see `ReloadReport.stale_importers`
- Writing to a field of a value type (`ClassSymbolNative.is_value_type`) which is itself a field, an array item
  or a result of a call is a compile error: `unit.pos.x = 1` changed a copy, silently. Assign it back instead:
  `var pos = unit.pos`, `pos.x = 1`, `unit.pos = pos`
- A module may have more than 128 globals of its own, static fields included: they are declared with an opcode
  of their own, `DeclGVar`

### Fixed
- A native method called on a global variable got another variable as `self` (`exec.GetSelfRef()`), so a change
  it made to a struct-like value was lost. With more than 127 symbols before the variable it didn't compile
- Using a VM after an error of a script could crash the process: `VM.Tick` ran the failed fiber again from the
  middle of an opcode and could release or tick the others twice, `VM.Execute` ran on what was left of the
  failed call. A failed fiber is stopped now, its defers are run once it's released: on the next `Tick` or `Stop`
- After an error in `init()` or in an initializer of a global, `VM.LoadModule` and `VM.Reload` left the module
  registered: the next load reported success, a reload could pick the broken one. Nothing of a failed load stays
  now, and a failed reload leaves the old module
- A change made to a struct-like value by its native method was lost if called on a static field of a script class

## [3.0.0-beta68]

### Changed
- The module format version is 6: a compiled module and a compile cache of an earlier one are refused
  and must be rebuilt. The index of a module's `init` is the one among its functions, the header has no
  list of required bindings (`ModuleLoader.RequiredBinding`), always empty since beta57

### Fixed
- `static func init()` of a module wasn't called, another function was, if native bindings had a namespace
- `CachingModuleLoader` threw `IndexOutOfRangeException` for a module with initialized global variables: one
  written before it was set up had their number as 0

### Performance
- Registering a native function no longer scans the ones registered before it in the module

## [3.0.0-beta67]

### Fixed
- The hash of a `ProxyType` is of the last name of its path, so it's the same once the type is declared: it
  changed for a type declared after the hash was taken (written as `Item`, resolved to `fns.Item`)

## [3.0.0-beta66]

### Added
- `ReloadReport.stale_importers`: the loaded modules which import a reloaded one declaring types. They hold
  its old types (`is`, a cast and a call by an interface fail on new instances) until reloaded as well

### Changed
- `ProxyType.path` is what was written and stays so once the type is resolved, it's not rewritten with the full
  path of the type; `ToString()` gives the full one as before. It's read only, `resolved` and `resolver` are
  private (`Get()` gives the type), `Clear()` and `IsNull()` are removed (`IsEmpty()` is the check). The hash
  of a proxy doesn't change when it resolves

### Fixed
- Two type references which don't resolve are equal only when their names are: any two of them were, so
  a mistyped type name matched another mistyped one

## [3.0.0-beta65]

### Changed
- The module format version is 5: a compiled module and a compile cache of an earlier one are refused
  and must be rebuilt. The type references of a module are written so that each refers only to the ones
  before it, and are read in order: `Marshall.WriteTypeRefs` gives no offsets, `IReader.BeginJump`/`EndJump`,
  `TypeRefIndex.SetAt`/`IsValid` and `SyncContext.type_refs_reader`/`type_refs_offsets` are removed
- `&`, `|`, `<<`, `>>` and `~` work on 64 bits, as the rest of `int` does: they took the operands as 32-bit ones,
  and one out of that range gave a result which depends on the CPU. What differs: `1 << 31` is 2147483648, not
  -2147483648; a shift doesn't wrap at 32 bits, mask the result (`& 0xFFFFFFFF`) where it must
- A hex literal is of 64 bits, not of 32: `0x1FFFFFFFF` compiles, `0xFFFFFFFFFFFFFFFF` is -1. A longer one is an
  error at the literal, it was an overflow exception without a place

### Fixed
- A call by an interface threw 'Index was outside the bounds of the array' on an instance of a class two or
  more levels below the one implementing it (`class A : I`, `class B : A`, `class C : B`)

## [3.0.0-beta64]

### Changed
- The module format version is 4: a compiled module and a compile cache of an earlier one are refused
  and must be rebuilt. A script function stores its index in the module, and there is a new opcode,
  `GetRefScalar`
- An instance of a script class holds its fields only: no slots for methods and static fields. A host which
  indexes the `ValList` of an instance must use `FieldSymbolScript.slot_idx`, not `scope_idx` (it is the
  index among the members of the class, as before). The getter, the setter, `VM.GetFieldValue` and
  `VM.SetFieldValue` are not affected
- `ModuleDeclared.Setup` walks what a class declares, not what it inherits, and puts each function and
  global variable at the index it was compiled with

### Fixed
- A pointer to a function called another one when a namespace was opened more than once in a file
- `VM.Reload` of a module with a static field of a script class threw `ArgumentOutOfRangeException`
- The `ClassSymbolNative` constructor taking a super class without interfaces dropped its `native_comparer`
- A name taken by a namespace of an import of an import is reported once, by the project check which names
  both modules, not as 'already defined symbol' with the errors of a failed import after it

### Performance
- Reading a field, storing a value, `is`/`as` of a base class or an interface, creating an instance of a
  script class, a captured scalar read and a cold stack growth are faster (`aidocs/architecture/interpreter-perf-fib.md`)

## [3.0.0-beta63]

### Changed
- `ValList` and `ValMap` follow one rule for the references of their values, written at the top of `ValList`
  (docs, "Reference counting"). What changes: `ValList.AddRange` and `ValList.CopyTo(Val[])` retain the
  values they copy, the two containers used to share one reference. The indexer's set stays a raw write

### Added
- `At(idx)` is a method of every array, not of a native list only: a script reading `xs.At(1)` doesn't depend
  on what is behind `xs`

### Changed
- `MapTypeSymbol.MapCreate` takes the `VM`, as `ArrayTypeSymbol.ArrCreate` does, not the `ExecState`
- The check of an entry written to a map is one `MapTypeSymbol.CheckEntry` for a BHL map and a native one

## [3.0.0-beta62]

### Changed
- A field getter gives a value the caller owns, as an array or a map read does: the VM no longer
  retains what a getter returned. A getter which gives a refcounted object somebody else holds must
  retain it (`v.SetObj(obj, type); v._refc?.Retain();`), else the object loses a reference on each read

### Fixed
- A field getter which makes a value (a pooled holder of a struct field, `ValHolder<T>.NewVal`) left it
  with a reference nobody released: the holder never went back to its pool, each read allocated one
- A static field getter and an instance one follow the same rule now (a static one wasn't retained)

## [3.0.0-beta61]

### Added
- Native maps: `NativeMapTypeSymbol<K, V>` puts a C# `IDictionary<K, V>` behind a script map `[K]V`, as
  `NativeListTypeSymbol<T>` does for a list. `DefineOnce` defines it, `SetMap` gives the script the
  dictionary itself, `CopyTo` copies a script map into a new dictionary (docs, "Native maps")

### Changed
- `MapTypeSymbol.MapTryGet` and `MapEnumeratorCurrent` give values the caller owns (retained): a
  native map makes a value for each read, which nobody else holds. Whoever calls them releases the
  values instead of retaining them
- `NativeListTypeSymbol<T>.CopyTo` of a native list of the same item type copies its items as they are,
  with no conversion of each one to a `Val` and back. It's still a copy: the list gets a new one

## [3.0.0-beta60]

### Changed
- `native2val` of a native list type gives a value the caller owns: a converter which makes a value
  tracking a refcounted item (`Val.NewObj`, `SetObj`) retains the item itself.
  `NativeListTypeSymbol<T>.OwnedVal`, which guessed it on each item read, is removed: a converter
  which retained already got a second reference from it

## [3.0.0-beta59]

### Added
- `ValList<T>`, the typed view of a BHL array a native function gets as `IList<T>`, can write:
  `Add`, `Insert` and the indexer's set no longer throw `NotImplementedException`. It needs the
  conversion back, so the view is made of the native list type:
  `ValList<T>.New(val_list, native_list_type, source_type)`. One made the old way, with `val2native`
  only, still reads and throws `InvalidOperationException` on a write

### Fixed
- A refcounted item read from a native list (`xs[0]`, `At`) lost a reference of the
  list's on each read: the value given to the script now has a reference of its own
  (`NativeListTypeSymbol<T>.OwnedVal`)

### Changed
- `NativeListTypeSymbol<T>.CopyTo(src, ref list)` gives the list (`List<T>`, a `List<T>` kept as
  `IList<T>`, a struct list) a new one instead of updating the one it had: a script which read a
  list field and then assigned it no longer sees the list it read change. A list of another class
  kept as `IList<T>` is updated in place as before

## [3.0.0-beta58]

### Added
- A compiled file has a fingerprint of the native bindings it was compiled against
  (`Types.NativesFingerprint()`: native functions and methods in the order they are indexed in, with
  their signatures; the members of native classes, fields with their types). `ModuleLoader` compares it with the one of its `Types` - the bindings
  are registered before the loader is made - and on a mismatch prints a warning, or throws
  with `strict_natives: true` (`ModuleLoader`, `VM.FromBytecode`). No new file format; a file
  compiled earlier is not checked. See `docs/csharp-bindings.md`

## [3.0.0-beta57]

### Removed
- Named bindings. `bhl.proj` has no `bindings` array: its bindings are `bindings_sources` (and
  `bindings_dll`), with one `IUserBindings` entry which registers everything. Gone with it: `[BhlBinding]`, `BindingsRegistry` (the discovery
  of bindings by reflection, the version and the registration order checks), `Types.RegisterBindings`,
  `Types.RegisterBindingsVersion`, `ModuleLoader.RequiredBindings`, the `BindingInfo` function of
  scripted bindings. The host registers its bindings itself: `new MyBindings().Register(types)`,
  then `new VM(types, ..)` or `VM.FromBytecode(stream, types)`, which no longer finds them.
  The file format is the same: the list of required bindings in the header stays, always empty

## [3.0.0-beta56]

### Added
- `FuncSymbol.TryGetArgsInfo`: the host checks the values it is about to pass to a script function
  against its signature - their number, default arguments considered, and the type of each - and
  gets an error text instead of a corrupted call. The `FuncArgsInfo` it makes uses the default
  values of the omitted trailing arguments, which `vm.Execute(fs, args)` alone doesn't. For
  functions the script picks: found by an attribute, named in a config. See `docs/csharp-bindings.md`

## [3.0.0-beta55]

### Added
- A compiled file lists the names of the attributes each of its modules uses, so the host finds
  the modules having `@name` symbols without loading any: `ModuleLoader.TryFindModulesWithAttr`,
  `ModuleLoader.AttrsIndexed`, `ModuleLoader.Entry.attrs`. No new file format: an earlier runtime
  reads such a file as before, and a file compiled earlier has `AttrsIndexed` false. Costs a byte
  per module. See `docs/csharp-bindings.md`
- `bhl dump`: a module has `attrs`

### Changed
- The compile cache has a new layout: the first build after the update compiles everything

## [3.0.0-beta54]

### Changed
- **Breaking:** the name of a native module starts with a colon: `import ":std"`, `import ":std:io"`,
  `import ":std:symbols"`, they were `std`, `std:io`, `std:symbols`. A name starting with `:` is
  looked up among the native modules only and any other name among the files only, so a native
  module no longer shadows a script file of the same path. An import written the old way says
  what it is now: `invalid import 'std': a native module is imported as ':std'`. Namespaces are
  as they were (`std.io.WriteLine`). See `docs/imports.md`
- **Breaking:** `Types.RegisterModule` rejects a module whose name doesn't start with a colon. A
  name of one word is BHL's own (`:std`, `:unity` of UnityBHL), anyone else's starts with a
  vendor: `:bitgames:reflect`

## [3.0.0-beta53]

### Changed
- **Breaking:** a native module is named with a colon, which tells it from a script file in an
  import: `import "std/io"` is `import "std:io"`. See `docs/imports.md`
- **Breaking:** the module `std/bind` is `std:symbols` and its namespace is `std.symbols`
  (`std.symbols.NewClassSymbolNative(..)`), in C# the class `std.bind` is `std.symbols`. The
  name no longer reads as one of the `bind:` modules native bindings of a project are put in

### Added
- `VM.TrackLeaks()` / `VM.DumpLeaks()`: the objects still alive, who holds them and their
  cycles. Compiled in only with the `BHL_TRACK_LEAKS` define, which the `bhl` tool and the
  tests have and `bhl_runtime` doesn't. See `docs/csharp-bindings.md`

## [3.0.0-beta52]

### Added
- Method pointers: `obj.Method` taken as a value is a func pointer bound to the object, which
  it captures and keeps alive: `func void(int) hit = unit.Hit`. Virtual, interface, native and
  coroutine methods are supported, methods with `ref` arguments are not. See `docs/oop.md`
- A func name with several signatures used as a value gives the one of the type it is assigned
  or passed to. It used to give the first one

## [3.0.0-beta51]

### Added
- Constructors: a method named like its class and declared without a return type, called with
  `new Foo(..)`. Overloads, default and named arguments work as for any call, `new Foo(..) {..}`
  runs the constructor first. See `docs/oop.md`
- `base(..)` as the first statement of a constructor calls a constructor of the base class, the
  one without arguments is called automatically. A class declaring no constructors is created
  by its base's
- `ClassSymbolNative.DefineCtor` gives a class bound from C# constructors with arguments, also
  in bindings read from sources. See `docs/csharp-bindings.md`
- LSP: signature help after `new Foo(`, go-to-definition leads to the constructor picked, a
  constructor's name is renamed together with its class

### Changed
- **Breaking:** a method can't be named like its class. `func Foo() {..}` inside `class Foo`
  used to be a void method callable as `f.Foo()`, now it is a constructor, and with a return
  type it is a compile error
- **Breaking:** a class with constructors but none without arguments can't be created with
  `new Foo` or `{..}`
- The table of local variables is kept the way it is stored, lookups by a debugger scan it

## [3.0.0-beta49]

### Changed
- **Breaking:** format 3 of compiled files changed without a new number: name paths and the
  table of local variables are stored differently. Files compiled by beta48 must be recompiled,
  and a beta48 runtime can't read the new ones
- `Marshall.Sync` throws if an object of a derived type is written as its base, such an object
  needs `SyncGeneric`

### Fixed
- Loading a module no longer allocates for an empty set of interfaces or an empty array of constants

## [3.0.0-beta48]

### Changed
- **Breaking:** new format of compiled files, version 3. Files compiled by earlier versions are
  rejected and must be recompiled, and an earlier runtime rejects the new ones
- One `ModuleDeclared.FORMAT_VERSION` replaces `ModuleLoader.COMPILE_FMT` and
  `ModuleDeclared.STREAM_VERSION`
- Compiled files can get new trailing fields without another break: a reader skips the ones it
  doesn't know and keeps defaults for the ones a file doesn't have
- A compiled file starts with an index of its modules, so opening it no longer reads every module
- Attributes are stored together with the symbol they are on
- `bhl dump`: a module has `codec` and `blob` instead of `format`, the file has no `version`

### Fixed
- Compiled modules were padded with unused bytes: an uncompressed file is about a third smaller

## [3.0.0-beta47]

### Added
- Attributes: `@name(args)` on classes, interfaces and their methods, enums, functions, fields and
  global variables. Bindings declare them with `AttrSymbol`, the host reads them from `Symbol.attrs`.
  Arguments must be constants. Stored at the tail of a compiled module, so an older runtime still
  loads it
- LSP: attributes are highlighted, have hover, go to definition and find references, and are
  suggested after `@`

## [3.0.0-beta44]

### Added
- `ProfilerStats.Dump()`: self time totals per kind, and a `max ms` column with the longest
  single sample of each row, which is what shows a hitch

## [3.0.0-beta43]

### Added
- `ProfilerTotals`: an `IProfiler` which only sums the time spent in the VM itself, in native calls
  and in native coroutines, with an estimate of its own measuring cost

## [3.0.0-beta42]

### Changed
- `IProfiler.Begin` takes a `ProfilerSample` kind instead of `bool resumed`: a script function,
  a resumed one, a native call or a coroutine tick. `ProfilerStats.Dump()` has a `kind` column and
  no longer merges a native and a script function of the same name

## [3.0.0-beta41]

### Added
- `BHL_PROFILER`: the VM reports script functions, native calls and coroutine ticks to
  `VM.profiler` (`IProfiler`, a `Begin`/`End` pair which maps onto Unity's `Profiler.BeginSample`).
  `ProfilerStats` is a ready collector of self/inclusive time and call counts per function.
  See `docs/profiler.md`

## [3.0.0-beta40]

### Added
- `ClassSymbolNative.default_init`: what a variable of this type holds when it was declared and
  never assigned, called by `VM.InitDefaultVal` (the TODO which sat there). It is the type's **zero**
  value, not its constructor - `new X()` is the binding's business and may well be something else,
  so `Rot r` stays zero while `new Rot` runs the creator, as C#'s `default(T)` and `new T()` differ.
  Only a value type kept in `Val.obj` needs it: zeroed `Val` slots would leave it with no object at
  all, and a value type has no null to be, so reading a field of one threw a `NullReferenceException`.
  A type which doesn't set it behaves exactly as before. Called with a null `exec` - a default is
  made outside execution (an instance's fields, a hot reload)

## [3.0.0-beta39]

### Added
- The C# bindings reader takes `x.member = <expr>`, so a `.cs` source can set a flag on a symbol
  it just made - `ClassSymbolNative.is_value_type` is what it exists for. Only a member of a
  local: a bare local, a static (several `Types` coexist, each with its own symbols - a static
  would hold whichever registration ran last) and a member reached through a value type (Eval
  hands out a copy, the write would be lost) are each refused by name

## [3.0.0-beta38]

### Added
- `BHL_OPCODE_STATS`: counts executed opcodes and adjacent pairs, reported by
  `VM.OpcodeStats.Dump()`. A diagnostic for choosing what to specialize; compiled out unless
  defined

### Changed
- A list or a map of the wrong native type names both the type it has and the one it was
  expected under, instead of the object's name alone
- The VM calls into the debugger only under `UNITY_EDITOR` or `BHL_DEBUGGER`, instead of testing
  for one on every opcode in every build. A player that hosts `BHLDebugServer` must now define
  `BHL_DEBUGGER`; `StartListening()` throws without it rather than listening for breakpoints
  that never fire

## [3.0.0-beta37]

### Added
- `BHL_IL2CPP_FUNC_PTR`: dispatch opcodes through `delegate*` under IL2CPP instead of a
  managed delegate per opcode. Off by default - it needs an IL2CPP that emits `calli`, and
  the build fails outright where it does not, so a project opts in and finds out at once.

## [3.0.0-beta36]

### Added
- `?.` in a call statement: `foo?.bar?.Hey()` runs the rest of the chain only while the links
  hold something, and drops the statement the moment one is null. A call statement only -
  anywhere else the chain would have to produce a value when it short circuits, and there is
  no honest one for `int` or `bool`, so `int x = foo?.Count()` and `take(foo?.Get())` are
  errors rather than a made up zero
- `ClassSymbolNative.is_value_type`: a native class standing for a value - a `Vector3`, a
  `Color` - is never absent, so comparing one with `null`, assigning `null` to it or reaching
  through it with `?.` is now a compile error naming the type instead of a check that is always
  false. Opt in, so an ordinary native class is nullable as before

### Fixed
- `CoroutinePool.Del` no longer throws on a coroutine it never handed out. A binding returning
  its own `Coroutine` instead of `CoroutinePool.New<T>()` has a null pool, and the release path
  dereferenced it; such a one is destructed like any other and then dropped rather than pushed
  into a free list it doesn't belong to

## [3.0.0-beta35]

### Added
- Native funcs may share a name when their signatures differ: `Abs(int)` and `Abs(float)` can
  both be defined, and a call takes the one its arguments fit. Matching is by exact argument
  types for now - an `int` is not offered to a `float` parameter, so a promotion added later can
  only accept more programs, never reject one that compiles today. Native methods of a class
  overload the same way, inherited ones included, and so do an interface's - a class then
  satisfies it only by implementing each signature rather than the first method under that
  name. Script funcs overload too - at namespace level, as class methods and as interface
  members, including over a native one. A signature already taken is still a redefinition, and
  'already defined' for a method now points at its name rather than at the start of its
  declaration. A name carrying a `virtual` or an `override` can't be overloaded: an override
  looks its base up by name and would get whichever came first
- `VM.TryFindFuncAddrs(path, addrs)`: every func under a name, for a host calling a script
  func by name. The caller tells them apart through `FuncAddr.symbol.signature` and starts the
  one it meant. `TryFindFuncAddr` still answers with one of them, so nothing has to change

## [3.0.0-beta34]

### Added
- `BindingsRegistry.RegisterRequiredBindings` is back as an `[Obsolete]` forwarder to
  `EnsureRequiredBindings`, which beta32 renamed without one. A host stays compilable across the
  bump instead of moving in lockstep with it; the forwarder goes at the next major

## [3.0.0-beta33]

### Added
- The C# bindings reader recognizes `types.RegisterBindings(new LibBindings())` and ignores it:
  every binding is its own `bhl.proj` entry, so the class named there is loaded by that entry.
  Without this the call fails to compile, since no C# type lookup of ours can resolve it

### Fixed
- A binding registering in a different order than the bytecode was built with is now a hard
  failure at load. A native symbol's index into its module is its registration position and
  that index is what the bytecode carries, so a different order silently called a different
  function

### Changed
- An included bhl.proj's bindings entries are folded in ahead of the including project's own,
  so a library registers before whatever depends on it. Only projects mixing their own
  `bindings` entries with included ones are affected; a legacy `bindings_sources` project has
  a single entry either way
- `Types.RegisterBindings` requires a `[BhlBinding]`: without one nothing can require the
  binding, check its version or pin its place in the registration order, and a forgotten
  attribute looked exactly like a binding that meant not to have one
- A bindings entry supplies exactly one binding, the one it is named after. Sources declaring
  several now ask for an entry each, instead of `name` matching whichever one it liked
- The duplicate check is on the declared names rather than the entry names, so the same binding
  arriving through two entries is caught

## [3.0.0-beta32]

### Added
- `Types.RegisterBindings(IUserBindings)`: attaches bindings the caller already holds, reading
  `[BhlBinding]` off that one instance's type. No domain scan, no `Activator` - under IL2CPP a
  scan materializes metadata that is never released

### Changed
- **Breaking for hosts calling it directly:** `BindingsRegistry.RegisterRequiredBindings` is now
  `EnsureRequiredBindings`: whatever `Types` already carries is only version checked, and the
  registry is consulted only for what's left. A host registering all of its bindings explicitly
  never triggers the scan; drivers with no compile-time knowledge of the binding classes keep
  working as before

## [3.0.0-beta31]

### Fixed
- The compile cache rebuilds the result when the list of the compiled files changes: a file renamed or deleted keeps
  the others' mtimes older than the result, so the build was skipped ("no stale files detected") and the result kept
  the old modules. The list's signature is `<tmp_dir>/<result>.files`, written after the result

## [3.0.0-beta30]

### Changed
- `Types()` attaches the prelude (`PreludeBindings`) directly instead of through `BindingsRegistry`:
  the registry's first use scans every assembly which references bhl (`GetTypes()`, under IL2CPP
  that metadata stays resident), so a VM whose bytecode requires no registry bindings no longer
  pays for it at startup. The registry still lists the prelude (`IsRegistered`, `TryGetVersion`).

### Fixed
- The compile cache rebuilds modules when a bindings source matched by a glob (`autobind/*.cs`)
  changes: `CollectBindingsFileDeps` checked each `bindings_sources` entry as a file, so only
  literal paths were watched, and cached modules kept stale indices of the native functions
  (a call landed on another binding at runtime)

## [3.0.0-beta29]

### Added
- `is` can bind the cast result to a variable: `if(b is Foo f) { f.x }`. The variable is
  assigned before the rest of the condition, so `b is Foo f && f.x > 0` works; it holds `null`
  when the check fails. The name must be on the same line as the type. Scalars can't be
  matched, they have no `null`

## [3.0.0-beta28]

### Changed
- `ValHolder<T>` pools per thread like the other pooled types, so `New()` and `NewVal(type, v)`
  no longer take a `VM` and the holder no longer keeps one. Two VMs on a thread share a pool on
  purpose: a reloaded VM inherits a warm one. `vm.GetHolderPool<T>()` is gone, replaced by
  `ValHolder<T>.Pool`, and `ValHolder.Outstanding` reports holders rented and not returned
- `ArrayTypeSymbol.ArrCreate` takes a `VM` instead of a `VM.ExecState` - it only ever used
  `exec.vm`

### Fixed
- `ValList<T>` and `RefcList<T>` recycle into the current thread's pool rather than the one they
  were rented from, so an object released on another thread can't have two threads pushing into
  one unsynchronized stack

## [3.0.0-beta27]

### Added
- `Types.IndexType<TTag>(type)` / `Types.GetIndexedType<TTag>()`: O(1) access to a binding's own
  types from C#, keyed by a tag type the binding declares. The index is global and the symbol per
  `Types` - several `Types` coexist (a compile's, the VM's, an editor tool's) and their symbols
  compare unequal, so a binding keeping the symbol in a static has whichever `Register()` ran last
  silently own it. Tags should be structs. Indices are never serialized, unlike `module_idx`

## [3.0.0-beta26]

### Changed
- `std.bind.DefineVirtualMethod(cl, name, ret_type, args)` takes its arguments as `params`, so a
  method without any is declared as `DefineVirtualMethod(cl, "Awake", Types.Void)`. A `.cs` bindings
  source read by `CsSourceBindings` had no way to pass an empty one: the straight-line subset has
  neither generic calls (`Array.Empty<FuncArgSymbol>()`) nor array creation (`new FuncArgSymbol[0]`),
  and `null` faults on `args.Length`. Source compatible - an explicit array still binds

## [3.0.0-beta25]

### Changed
- The `.cs` bindings reader keeps an explicit `new Origin(file, line)`: only a bare `new Origin()`
  points at the registration code. A generated binding passes its C# declaration (UnityBHL's
  bindgen), so the LSP's go to definition of a native symbol jumps to the hand written code.

## [3.0.0-beta24]

### Added
- A `bhl.proj` pulled in through `includes` may list the legacy `bindings_sources`, relative to it:
  they join the including project's `bindings_sources`, read together with its own under its one
  `IUserBindings` entry point - a package's generated bindings the project registers itself. An
  included `bindings_dll` or `bindings_manual_build` is still an error (see docs/csharp-bindings.md).

## [3.0.0-beta23]

### Fixed
- The Unity package compiles again (broken since beta15): the cached declared versions of `.cs`
  bindings were written with `File.Move(src, dst, overwrite)`, an overload only .NET Core 3.0+ has,
  so Unity failed with `error CS1739` in `src/front/cs_bindings.cs`. The cache file is now swapped
  in with `File.Replace` (`File.Move` when there's none yet), still atomically.

## [3.0.0-beta22]

### Changed
- Bindings discovery no longer reflects over every loaded assembly. `BindingsRegistry` walked
  `AppDomain.CurrentDomain.GetAssemblies()` and called `GetTypes()` on each, which materializes
  every type in the assembly - under IL2CPP that metadata is initialized from
  `global-metadata.dat` and never released, since there is no class or assembly unloading, so
  the walk turned a lazy design into "all of it, resident for the process lifetime". It also ran
  unconditionally: `Types()`'s constructor asks the registry for the prelude, so merely
  constructing a `Types` walked everything.

  Implementing `IUserBindings` requires a *direct* reference to the assembly declaring it, so
  the assembly reference table - which costs no type loading to read - rules out everything
  else. An assembly whose references can't be inspected is scanned anyway, so a runtime without
  that support is no worse off than before, and no binding can be silently missed. On a trivial
  CLI compile, 37 assemblies and 10470 types in 61ms became 2 assemblies and 689 types in 5ms.
- `BindingsRegistry.GetForAssembly` reflects the assembly it's given rather than walking the
  whole domain and filtering afterwards. Its only caller, `DllBindings`, passes the assembly it
  just loaded. The assembly is now also honoured if it never landed in
  `AppDomain.CurrentDomain`, where before it yielded nothing and surfaced as
  "IUserBindings instance not found".

### Documentation
- `docs/lsp.md` and `docs/dap.md` corrected against the implementations: the DAP request table
  was missing all of stepping (`next`, `stepIn`, `stepOut`) plus `evaluate`; the `example/dap/`
  paths it referenced were moved to another repo; the `BHL_DEBUGGER` define it described doesn't
  exist and the adapter is compiled into the VM assemblies unconditionally. `docs/lsp.md`
  described missing/unused import handling as happening on save, one of them "as a workspace
  command" - they are the "Add missing imports" and "Organize imports" code actions, and the
  only registered command is `bhl.reload`.

## [3.0.0-beta21]

Documentation only - the shipped binaries are identical to beta20.

### Documentation
- `using` is documented in `docs/namespaces.md`: both forms, how they compose with full
  qualification, that they are scoped to the declaring file and not re-exported, and the
  errors with their actual messages.
- Fixed docs that didn't match the compiler, found by compiling all 110 `bhl` code blocks in
  `docs/`: `trace()` is a test-only binding and six docs called it (now `std.io.WriteLine`);
  `docs/operator-overloading.md` documented a BHL syntax for declaring operators that doesn't
  parse, they're definable only on a C# bound class; `docs/oop.md` used `new X { f = v }`
  instead of `X x = {f: v}` and documented map literals, which don't exist - maps are created
  empty and filled by assignment; plus a braceless `if`, an unparenthesized call as an `if`
  condition, and `func coro void ptr` instead of `coro func() ptr`.
- `docs/imports.md` no longer claims a duplicate import is silently ignored - it's an error,
  only a self-import is ignored.

## [3.0.0-beta20]

### Added
- `using <namespace>` brings a namespace's members into the module unqualified, and
  `using <alias> = <namespace>` binds a short name to it instead. Only a consumer *outside* a
  namespace ever had to spell the full path - inside one, unqualified access to its own
  members, relative access downward and enclosing scope access upward all already worked. The
  workaround was to reopen `namespace foo { }` in the consuming file, which works but silently
  puts anything declared there into that namespace.

  Both forms are private to the module declaring them, so neither is re-exported to modules
  importing it - a module is a file in bhl, so this is the same scoping as C#'s file level
  `using`. A `using` colliding with a local symbol is reported as `already defined symbol`.
  The alias form cannot collide with the namespace's contents at all, which makes it the safer
  choice for a large namespace.

  **`using` is a new keyword**, so a script using it as an identifier no longer parses.

## [3.0.0-beta19]

### Fixed
- A trailing wildcard in `src_dirs` matches directories. `Glob` resolves its final segment with
  `GetFiles`, which is right for a bindings `sources` pattern like `autobind/*.cs` but not for a
  source dir one: `libs/*` returned the files under `libs`, which `Setup()` then dropped as
  non-directories. The result was an empty build, and a silent one - a wildcard matching nothing
  is deliberately quiet, since an absent unversioned package dir is legitimate. A wildcard in a
  middle segment (`pkgs/*/Runtime`) always worked, as did a plain dir, which recurses anyway.

## [3.0.0-beta18]

Follow-ups to the library `name` introduced in beta17 - worth taking if you adopted it.

### Fixed
- A library declaring a `name` may no longer also declare `inc_dirs`. They were redundant (its
  `src_dirs` are already on the include path under its name) and actively harmful: the entries
  carried its name onto whatever they covered, including the including project's own files, and
  their mere presence made that project's `inc_dirs` non-empty - suppressing the `src_dirs`
  fallback that put its own sources on the include path. A project including such a library
  could no longer import its own modules. A library without a `name` may still declare
  `inc_dirs`, which is how it made its files addressable before.
- `import "/mylib/util"` reaches a named library. A leading separator has always been tolerated
  and meaningless - the combined path normalizes the same - but the new prefix match saw it and
  refused, so the two spellings disagreed.

## [3.0.0-beta17]

### Added
- A `bhl.proj` pulled in through `includes` may declare a `name`, and every module it
  contributes is then named `<name>/<path under its dirs>` whatever the including project does
  with its `inc_dirs`. Module identity used to come from stripping the first matching include
  path prefix, so it was decided by the consumer rather than the library: two libraries each
  rooted at their own `inc_dir` collided on any shared filename, and a library's own absolute
  imports were only valid under one particular consumer configuration. A BHL `namespace` never
  helped, since symbol namespacing and module identity are independent mechanisms. A named
  library is reachable only through its name, its declared name wins over a prefix-less
  `inc_dir` covering the same files, and its dirs are always on the include path so a consumer
  can't make it unreachable. Two libraries claiming one name is an error naming both projects.
  Declaring no name keeps the previous behaviour, so this is opt-in - but note that adopting a
  name changes that library's module names, which key `.bhc` entries, the build cache and any
  runtime `LoadModule(...)` call.

### Fixed
- A module is named by an include dir that actually contains it. The prefix match was a plain
  string test, so an inc dir `<root>/src` also covered `<root>/srcx/b.bhl` and named that
  module `x/b` - the same name as a real `<root>/src/x/b.bhl`. Two unrelated files in unrelated
  directories then failed the build as an ambiguous module, with no way out short of renaming a
  directory.
- Each source file is collected once. `src_dirs` may overlap, directly or after `includes`
  folded in another project's dirs, and the same file twice was reported as a module ambiguous
  with itself - naming the very same path on both sides - and threw on a duplicate key while
  the LSP indexed it.
- A `src_dir` that doesn't exist is reported. It used to be dropped silently, so a typo quietly
  built a project missing whatever that directory held; the guard meant to catch it ran after
  that filtering and could never fire. It's a warning rather than an error, since listing a
  generated dir that isn't there yet is a legitimate setup. A wildcard matching nothing stays
  quiet, as before.
- A file under no include dir at all says what to do about it, instead of reporting that it
  "was not normalized according to include path".

## [3.0.0-beta16]

### Added
- A `src_dirs` entry starting with `!` excludes a subtree instead of adding one, and the source
  walk no longer descends into it. Sources gathering enumerated every file under every `src_dir`
  and then kept the `.bhl` ones, so assets interleaved with sources were rescanned on every
  build. On a project with 31530 level files sitting beside 291 modules, a no-op build went
  0.68s -> 0.16s and a one file change 1.26s -> 0.72s. An exclusion matching nothing is a
  warning, same as an unresolved wildcard include.

### Changed
- An incremental build only materializes the cached modules it needs - the stale files plus
  their transitive imports - instead of deserializing every cached module's symbols. Touching
  one file in a 9000 module project took 1.73s instead of 0.60s, three quarters of it spent on
  modules that hadn't changed. Modules outside that set keep their compiled bytes, which still
  go into the result and the cache blob. The build cache gained each module's project wide
  declarations so the cross-module duplicate check still covers a module that was never
  materialized, and its format version was bumped accordingly: **the first build after
  upgrading does one full rebuild**, then behaves as usual.

### Fixed
- A `bhl.proj` warning is reported once rather than twice.

## [3.0.0-beta15]

### Added
- `bhl run` resolves imports through a project: it takes `--proj`, and without one looks for the
  nearest `bhl.proj` walking up from the script. A script with an import could not run at all
  before - the import resolved to nothing and every symbol from it was unresolved. The project's
  bindings are loaded too, so a script using native symbols runs, not just one with imports.

### Fixed
- A chain member is resolved in the scope the chain narrowed to, never the enclosing ones.
  `f.helper()` found an unrelated global `helper` and then died downstream with an internal
  `Not instance type: helper` reported at `0:0`; `Foo.helper()` found it too and was blamed on a
  static/instance mismatch when the class simply has no such member.
- A name left over at the end of a lambda call chain is resolved:
  `func Foo() { return new Foo }().x` reported "incompatible types: 'int' and 'Foo'" instead of
  compiling, and gave an unknown member the same message.
- A method taken as a value on a lambda tail is rejected instead of crashing the VM:
  `func int() x = func Foo() { return new Foo }().m` compiled and then threw "Unable to cast
  object of type 'bhl.FuncSignature' to type 'bhl.ClassSymbol'". The same thing through a named
  function has always been rejected as "method pointers not supported".
- Editing a `.cs` binding invalidates the modules compiled against it. A sources-only entry has
  no dll to watch, so an edit left every module cached against symbols that no longer existed and
  the build reported success.
- A `bindings` entry combining a relative source path with `dll` builds: the generated `.csproj`
  is written into `tmp_dir` and carried that path verbatim, so MSBuild resolved it against the
  csproj's own directory (`error CS2001: source file not found`).

### Changed
- **Breaking for `IFrontPostProcessor`:** `AST_Call` and `AST_Block` are type hierarchies now and
  the `EnumCall`/`BlockType` enums are gone. `is AST_Call` and `tree.children` still work, but a
  post-processor switching on either enum has to move to type tests.
- Checking for duplicate globals no longer relinks every module: it merged each one into a single
  accumulating namespace that gained a link per module, making the check quadratic in module
  count on every build. 2.14s -> 0.01s at 12k modules.
- `.cs` bindings are parsed once per build instead of twice, and an incremental build with nothing
  to recompile no longer parses them at all - the declared versions it needs are cached in
  `tmp_dir`. A no-op build with a 20k-symbol binding went 520ms -> 135ms.
- A func parameter's default value is flagged by the frontend instead of inferred from its node
  having children. That held only because the default expression is the one thing ever attached
  to a param, so an `IFrontPostProcessor` attaching a child for any other reason would have
  silently changed the `DefArg` bytecode. The counts are unchanged.

## [3.0.0-beta14]

### Fixed
- The debugger stops on a `break` and on a `continue` again: their jump was emitted without a
  source line, so nothing mapped to those lines - stepping skipped straight over them and a
  breakpoint set on one could not resolve an address at all. Needs a recompile to take effect.
- A breakpoint can be set on a `defer`, `paral` and `paral_all` line: the opcode each of them
  emits carried no source line either, so only the statements inside the block had an address.

## [3.0.0-beta13]

### Fixed
- Resolving a type no longer races with the other compile threads: a `Types` hands the same
  interned `ProxyType` to all of them, and resolving one nulled its resolver reference while
  another thread was about to use it, so a compile could fail with a `NullReferenceException`
  that never reproduced. The reference is kept now and read once.

## [3.0.0-beta12]

### Changed
- Two native list types with the same item type but different names are different types now: they
  are backed by different native containers and conversions, so one is not assignable to the other
  any more. They used to compare equal while hashing apart, so a set of types missed them as well.
- An inheritance cycle longer than one step is a compile error, "inheritance cycle is not allowed":
  only direct self-inheritance was caught before, so `class A : B` with `class B : A` recursed until
  the stack overflowed and took the process down with it, while the interface equivalent was accepted
  silently. Both are rejected the same way now, for a chain of any length.

### Fixed
- `var a = null` is rejected whatever the expression looks like: the check compared the source text
  against "=null", so `var a = (null)` went through and the variable silently got the `null` type.
  It is checked against the type of the expression now, and the error points at the expression
  rather than at `var`.
- The check for a symbol declared in two modules no longer throws a `NullReferenceException` when the
  conflicting symbol is a namespace the check merged for itself, which belongs to no single module:
  it reports the conflict as intended, naming such a module `?`.

## [3.0.0-beta11]

### Changed
- The symbol factory no longer reads the class id of a native list type as a generic array: a native
  list type is written by its name and never by a class id, a module with it is an error now instead
  of a different type.

## [3.0.0-beta10]

### Added
- `NativeListTypeSymbol<T>.CopyTo(src, ref list)` copies a BHL array into a native list kept by the
  caller, a class (`List<T>`, `IList<T>`) or a struct (`HList<T>`): updated in place, created if
  null, null for a null array; the items read from the array are released after their conversion.

## [3.0.0-beta9]

### Changed
- `ValMap.GetEnumerator()` returns a struct enumerator, `foreach` over a `ValMap` in C# doesn't allocate.
- The message of a `VM.Error` starts with the message of the error itself, followed by the BHL stack
  trace; it used to be the stack trace alone.
- An item written into an array (`Add`, `Insert`, `a[i] = ..`) and an entry put into a map are
  checked against the item, key and value types at runtime, by `Types.IsStorableAs`: a typed
  container written through a variable of a wider type (`[]any`, `[any]any`) used to accept
  anything, so `[]int` could end up holding a string. Scalars are checked as scalars only, values
  without a type or of `any` (made by native code) are not checked.
- A cast to `int`, `float`, `bool`, an enum or `string` checks the value is a scalar: `(int)a` of an
  `any` holding a string or an object used to give `0` (`(float)a` left the string as is), now it's
  an "Invalid type cast" error. Values without a type or of `any` (made by native code) are not
  checked.
- `(bool)x` is a `bool` (`x != 0`), it used to keep the number and its type, so `(bool)5 == true` was
  false; `(float)x` is tagged `float`.

### Fixed
- A value overwritten during a `foreach` over its map (`m[k] = ..`) no longer throws "Collection was
  modified" on Unity's Mono (.NET Core never did): `ValMap` replaces values in its entries, not in the
  dictionary.
- A BHL `foreach` over a map no longer boxes each key and value (about 144 bytes per entry).
- `ValMap.DefaultComparer` never finds a scalar key equal to a non scalar one: in an `[any]T` map
  `0` was equal to `"x"` but not the other way round.
- `ValMap.Remove` releases the key stored in the map, not the given one (they differ for keys equal
  by a native comparer).

## [3.0.0-beta8]

### Added
- Hand-written C# bindings are read as is: anonymous delegates and lambdas passed as native
  code and `typeof(...)` as native types are accepted as arguments; constructors and fields with
  several variables are skipped.
- `NativeListTypeSymbol.DefineOnce<T>(ns, name, val2native, native2val, item_type)` defines a native
  list type unless it's already defined and returns it; `DefineOnce(ns, name, item_type)` is the one
  for C# bindings sources read by the compiler.
- `NativeListTypeSymbol<T>.SetList(ref val, list)` sets a native list of the type, or the BHL array
  itself when the list is a `ValList<T>` adapter of one; `ValList<T>.New(..)` takes the array's type
  for that, `Source`/`SourceType` expose them.

### Changed
- The examples use their C# bindings (`bindings.cs`) as the bindings sources instead of `.bhl`
  bindings declaring the same symbols.
- `BHL_REBUILD` cleans the Release build of the `bhl` tool, the one it runs, instead of Debug,
  so the tool is rebuilt from scratch.

### Fixed
- `ValList<T>.IndexOf`/`Contains` compare by `EqualityComparer<T>.Default`: no boxing of a struct
  item, a null item no longer throws.
- `ValList<T>.CopyTo(array, index)` copies to `array` from `index`, as `ICollection<T>` defines it,
  instead of copying the items from `index` to the start of `array`.

## [3.0.0-beta7]

### Added
- C# bindings sources read without compiling them (`CsSourceBindings`): a `bindings` entry
  listing `.cs` sources without a `dll` builds its symbols from the sources as if compiled with
  `BHL_FRONT`; the LSP watches and reloads them. The sources must be in a strict generated
  shape, see `docs/csharp-bindings.md`.
- The entry of C# bindings sources is `Register` of the class implementing `IUserBindings` (e.g.
  the project's runtime registration combining several generated modules, read as is), else the
  only `Register` of the sources.
- `Types.SetupType(name)`: sets up a native class or interface declared by bindings (used by
  `std.bind` and by generated C# bindings).

### Changed
- **Breaking:** `.cs` bindings sources without an explicit `dll` are read instead of being
  built into an auto-derived dll under `tmp_dir`. Set `dll` to keep building them.

## [3.0.0] - 2026-07-17

Initial release published to OpenUPM.

### Added
- BHL runtime for embedding in Unity — executes compiled `.bhc` bytecode.
- Optional in-editor compiler front-end, enabled via the `BHL_PARSER` / `BHL_FRONT`
  scripting defines when the ANTLR plugin is present.

### Packaging
- Tracked `.meta` files for stable GUIDs across installs.
- Declared `com.unity.nuget.newtonsoft-json` as a dependency.
- Minimum supported Unity version: 2021.3.
