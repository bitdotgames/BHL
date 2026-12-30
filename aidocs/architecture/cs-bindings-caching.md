# Caching the `.cs` bindings parser

`CsSourceBindings` reads C# bindings registration sources *without compiling
them* (`src/front/cs_bindings.cs`): it lexes/parses them into a
`CsBindingsProgram`, then interprets the `Register` entry against a `Types`
through `CsInterpreter`. Both halves used to be paid in full on every build,
which raised the recurring question: can the result be cached?

## What is cached today

**The parse, per instance.** `CsSourceBindings` memoizes
`CsBindingsProgram.Read`, so registering into several `Types` (the LSP) parses
the sources once.

There used to be a second cache, `<tmp_dir>/cs_bindings.declared`, for the
`(name, version)` pairs of `[BhlBinding]`: it went away with named bindings
(see the changelog, v3.0.0-beta57).

## What is deliberately *not* cached: `Register()`

Caching the registration output means persisting the symbols it defines. Every
native symbol type is explicitly listed in `NOT_PERSISTED`
(`tests/test_marshall.cs`) — `FuncSymbolNative`, `ClassSymbolNative`,
`EnumSymbolNative`, `FieldSymbol`, `InterfaceSymbolNative` — with the rationale
*"never written into a compiled module, native ones come from bindings"*. A
`.bhc` references native types by name, native functions and class members by
index, and resolves both against the live bindings (hence
`Types.NativesFingerprint()`), and `TestClassIdCreatesTheSameClass` enforces it.

It is *feasible*: the symbols are declaration-only, since the interpreter never
has real native code — a delegate argument becomes `null` or a static
placeholder (`FieldSymbol.PendingGetter`, `ClassSymbolNative.PendingCreator`,
see `CsInterpreter.Placeholder`). But it would require giving all of those a
`CLASS_ID` + `Sync`, removing them from `NOT_PERSISTED`, and re-resolving the
native `System.Type` bindings by reflection on load.

**It was measured and rejected.** Per build that recompiles at least one module:

| native symbols | parse | run |
|---|---|---|
| 500 | 11 ms | ~15 ms |
| 2 000 | 31 ms | 33 ms |
| 5 000 | 66 ms | 117 ms |

Symbol caching removes both columns — tens of milliseconds at a realistic
binding size, in exchange for inverting a core marshalling invariant. Note the
cost scales with the number of *registered symbols*, not source lines; a
synthetic 20k-symbol binding (1.4 s) badly overstates a real one.

## What was optimized instead

The interpreter enumerated reflection per invocation: constructors and methods
per call, and `FindImplicit` per argument per candidate overload. Memoizing the
three (`_ctors`, `_methods`, `_implicits`) cut `Run` by ~30% at every size with
no cache and no invariant touched.

The remaining superlinearity in `Run` is GC pressure from allocating the
symbols themselves — which a cache would not avoid either. `SymbolsStorage.Find`
is dictionary-backed, so `Namespace.Define` is *not* the quadratic culprit (cf.
[`CheckUniqueSymbols`](symbol-type-consistency.md)).

## Related: how paths in `bhl.proj` resolve

`ProjectConf.NormalizePath` resolves a path against the `bhl.proj` directory
only when it starts with `.`; a bare `"bindings.cs"` is returned unchanged and
so stays relative to the cwd. That rule is long-standing (it predates the
`0081c094` refactor that moved it) and all the examples use `"./bindings.cs"`.

It *used* to break the dll build: setting `dll` on such an entry writes a
generated `.csproj` into `tmp_dir`, which carried the relative path verbatim,
and MSBuild resolves a relative `<Compile Include>` against the *csproj's own*
directory — `error CS2001: source file not found`. `MakeLibraryCSProj`
(`taskman/tasks.cs`) now emits `Path.GetFullPath` for sources, `HintPath` and
`ProjectReference`, which pins the cwd-relative meaning at generation time and
leaves the `bhl.proj` convention itself untouched.
