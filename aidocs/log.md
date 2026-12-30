# aidocs log

Append-only. Entry format: `## [YYYY-MM-DD] <type> | <title>`. Recent entries: `grep "^## \[" aidocs/log.md | tail -5`.

## [2026-09-03] init | LLM Wiki bootstrap

Initialized the LLM Wiki methodology for this project: `aidocs/AGENTS.md`
(schema), `aidocs/index.md` (empty catalog), this log, and an always-on
"Documentation" section in the root `CLAUDE.md`. Categories seeded for this
project's domain: architecture, lsp, decisions, gotchas, testing, tooling.
No pages ingested yet — `docs/` (human language reference) was left as-is,
not duplicated into the wiki.

## [2026-11-04] query | Symbol/type system consistency audit

Audited `src/vm/symbol/`, `src/vm/type/`, `src/vm/scope/` (~6.3k LOC) for
internal inconsistencies, against `8d3c0abf`. New page:
`architecture/symbol-type-consistency.md`.

Six open defects, headline ones: indirect class-inheritance cycle recurses to
StackOverflow and kills the process (uncatchable — takes the LSP server down),
while the interface sibling silently *accepts* the same cycle; an NRE in the
two-day-old `Namespace.CheckUniqueSymbols` (`?.module.name` guards the cast,
not `module`); `Equals`/`GetHashCode` inverted on array types. Plus latent
items: `ProxyType`'s hash mutates on comparison (not live — nothing keys on it),
and `CLASS_ID` 7/24 are absent from `SymbolFactory` but unreachable, with 23
never used at all.

Also recorded the verified-sound list (Sync↔IndexTypeRefs pairing, no
Equals-without-GetHashCode, Setup idempotence) so future sessions don't
re-derive it.

## [2026-11-04] ingest | Fixed audit findings #1-#3

`CheckUniqueSymbols` NRE fixed (`faf873d8`), then the inheritance cycles:
`InheritsFrom` walks added to `antlr_proc.pass.cs` for both classes (linear
`super_class` chain) and interfaces (`inherits` graph, with a `seen` set), so
an indirect cycle is now a normal `inheritance cycle is not allowed` compile
error instead of a process-killing StackOverflow / a silent accept.

Repro note worth keeping: a class cycle only reproduces when both classes live
in the **same module** — split across two modules with no `import`, neither
name resolves and you get "not a class or an interface" instead. An earlier
cross-module repro attempt wrongly suggested the bug wasn't real.

Page updated: findings #1-#3 moved to a "Fixed" section; #4-#6 and the latent
items remain open.

## [2026-11-04] ingest | Fixed audit findings #4-#6

Finding #4 was reframed twice before it was right, worth remembering: it was
first written as "array Equals/GetHashCode are inverted", then as "composite
names aren't canonical", and both were wrong. A probe showed names *are*
normalized (the frontend resolves the proxy before building the composite), so
generic arrays/maps/tuples/refs/signatures are self-consistent. The real defect
was `NativeListTypeSymbol` alone, whose name is caller-supplied: measured a
`HashSet` missing an object its own `Equals` called equal. Fixed by including
the name in `Equals` - a behaviour change, `Types.Is(List_a, List_b)` is false
now.

#5 `HasDefaultArgAt` -> `i >= GetRequiredArgsNum()`, no behaviour change at its
one guarded call site. #6 dropped the `GetText() == "=null"` text comparison
for a check on the evaluated type, so `(null)` and deeper nestings are caught;
the caret moved from `var` to the expression.

Lesson recorded for future audits: a finding's *framing* deserves as much
verification as its existence. Two of the six here were real but described
wrongly, and acting on the first description would have made the code worse.

## [2026-11-04] query | Default-arguments limit

Asked whether the default-args cap could be lifted. New page:
`architecture/default-args-limit.md`. Decided no, for now.

Two things worth not re-deriving: the cap is **26**, not 28
(`32 - ARGS_NUM_BITS`), and it is not a constant to raise — `cargs_bits` is a
declared 4-byte operand on ~12 call opcodes, so any change bumps
`COMPILE_FMT` and invalidates every `.bhc`, and `FuncArgsInfo` is public API
reaching every native binding.

Costed three options. Widening the operand pipeline is out: 677 explicit
`new int[]{…}` literals in tests don't convert to `long[]`. Of the rest, the
smaller diff (two 4-byte operands) was rejected in favour of wide call-opcode
variants, which keep the hot path and all 42 existing call-opcode assertions
untouched — smallest permanent cost beats smallest diff.

## [2026-11-07] ingest | Caching the .cs bindings parser

Asked whether `CsSourceBindings` results can be cached so unchanged bindings
aren't re-parsed every compile. Landed two caches: the parse memoized per
process (it ran twice per build — once for the declared versions, once to
register), and the declared `(name, version)` pairs persisted in `tmp_dir`
keyed on source content. A no-op build with a 20k-symbol binding went 520ms →
135ms. The declared cache is written temp-then-rename because a build and the
LSP share the file and a torn read would look well formed with fewer entries.

Caching `Register()` itself was costed and rejected. Every native symbol type
is in `NOT_PERSISTED` by design — `.bhc` resolves natives by name against live
bindings at load — so caching them inverts that invariant. Measured prize at a
realistic binding size is tens of ms per recompiling build. Memoized the
interpreter's per-invocation reflection instead: ~30% off `Run`, no invariant
touched.

Also found while benchmarking: `NormalizePath` leaves a bare relative path
alone, which silently broke the generated `.csproj` when `dll` is set - fixed
by emitting absolute paths from `MakeLibraryCSProj` rather than changing the
long-standing `./`-prefix convention.

## [2026-11-07] ingest | Module identity and inc_dirs

Asked for a take on the `inc_dirs` design and the observation that every
library must sit under a uniquely named directory. Verified the constraint is
real: two libraries each rooted at their own `inc_dir`, each in its own BHL
`namespace`, still fail with `module 'util' ambiguous resolving` - symbol
namespacing and module identity are independent mechanisms.

The convention itself is standard (C, Python, Java all require it). What's
weaker is that it's unwritten and unenforceable: module identity is decided by
the consumer's `inc_dirs` rather than declared by the library, so the same
library source compiles under `inc_dirs: ["./A"]` and fails with 3 errors under
`inc_dirs: ["./"]`. Relative imports make a library's internal wiring position
independent but don't stabilise its module names.

Recommendation recorded: keep the resolution model, make the discipline
explicit via a `module_prefix` declared by an included bhl.proj - `includes`
already treats an included project as a unit with its own dirs and its own
forbidden fields. Sketch only, not implemented.

## [2026-11-07] ingest | A library bhl.proj declares its name

Implemented the sketch from the previous entry. An included bhl.proj may
declare `name`, and every module it contributes is named `<name>/<rest>`
regardless of the including project's inc_dirs. A named library is reachable
only through its name, its declared name beats a prefix-less inc_dir covering
the same files, and its dirs are always on the include path. Two libraries
claiming one name is an error naming both projects. No name means today's
behaviour, so it's opt-in.

Verified a project compiles to a byte-identical bundle under three different
consumer inc_dirs configurations, and that two libraries may both ship a
util.bhl - which positional naming couldn't express at all. The drm project
(no names declared) builds byte-identically to before.

`IncludePath` entries became `(dir, prefix)`; `ExpandIncludes` records which
library contributed each dir; `Setup()` carries that onto inc_path, including
through wildcard expansion of src_dirs.

## [2026-11-07] lint | docs/ audit against the compiler

Extracted all 110 `bhl` code blocks from docs/ and compiled each one, then
triaged the failures (most are statement fragments shown without a wrapping
func, which is fine). Seven real inconsistencies, all verified against the
compiler before fixing:

- `trace()` used in 6 docs (21 calls) is a test-only binding from
  tests/test_shared.cs, not shipped. Replaced with `std.io.WriteLine`, which
  docs/getting-started.md and docs/standard-library.md already used correctly.
- docs/operator-overloading.md documented a "Defining operators in BHL"
  syntax that doesn't parse - `funcDecl` requires a NAME and an operator symbol
  isn't one, and no test declares one in BHL source. Operators are native only.
- docs/oop.md used `new X { field = value }`; the real JSON initializer is
  `X x = {field: value}` (`jsonPair : NAME COLON jsonValue`).
- docs/oop.md also documented map literals (`{"key": v}`); there is no map
  literal at all - jsonArray holds values, not pairs, and keys must be NAMEs.
  Maps are created empty and filled by assignment, as docs/maps.md says.
- docs/defer.md used a braceless `if`, which isn't supported.
- docs/functions.md used `if isValid(x) {`; a *call* as an unparenthesized
  condition doesn't parse (plain `if true {` does). Likely deliberate - it
  would be ambiguous with a JSON initializer.
- docs/fibers.md used `func coro void ptr`; funcType is `CORO? FUNC retType?
  '(' types? ')'`, so it's `coro func() ptr`.
- docs/imports.md claimed duplicate imports are silently ignored; a duplicate
  is an error ("already imported 'x'"), only a self-import is ignored. (Fixed
  in the earlier 'using' docs commit.)

Verified-correct claims worth not re-checking: docs/standard-library.md matches
src/vm/std, and `static` functions really are module-private across imports.

## [2026-11-07] lint | docs/lsp.md and docs/dap.md

The earlier docs audit compiled code blocks, so these two were skipped - they
have none. Checked their prose against lsp/ and src/vm/dap/ instead.

docs/dap.md:
- the supported-requests table was missing `next`, `stepIn`, `stepOut` and
  `evaluate`, i.e. all of stepping, which is the debugger's main feature.
- `example/dap/unity/...` and `example/dap/vscode/...` don't exist; they were
  moved to another repo in 0ee6c82e and the doc was never updated. The console
  message the walkthrough quotes came from that removed script - BHLDebugServer
  logs nothing itself.
- the `BHL_DEBUGGER` define doesn't exist anywhere, and the claim that the
  adapter is excluded from bhl_runtime for "zero overhead" is false:
  bhl_runtime.csproj sits in src/vm/ with default globbing, so it compiles
  src/vm/dap/ too. Nothing runs until a BHLDebugServer is constructed.
- NOTE while fixing this I nearly introduced a fresh error, claiming
  breakpoints need --debug-info. They don't: that flag gates only
  `local_var_table` (variable names), `ip2src_line` is always emitted.

docs/lsp.md:
- "Fix missing imports on save" and "Remove unused imports on save (available
  as a workspace command)" were both wrong. There is no save hook - DidSave is
  a no-op with a comment saying fixes are offered as a CodeAction so the user
  decides. And the only registered command is `bhl.reload`. The real mechanism
  is two code actions: "Add missing imports" (quickfix) and "Organize imports"
  (source.organizeImports).
- after `bhl.reload` the message is "reloaded", not "indexed" as implied.

Verified-correct and not worth re-checking: the incremental recompile claim
(only the changed file and its direct importers are reprocessed), both quoted
log formats, the completion claims including auto-inserted imports
(AdditionalTextEdits), the bhl.proj/bindings watching, the commands table,
`bhl lsp --log-file`, the BHLDebugServer API and its default port 7777.


## [2026-12-04] query | Where the interpreter's time goes (fib vs C#)

Profiled `fib(15)` on CoreCLR: new page `architecture/interpreter-perf-fib.md` with the cost model,
the profile, five measured experiments and the remaining levers. No code merged.

## [2026-12-04] ingest | Register VM spike for fib

Added `bench/bench_fib_reg.cs`; result (39.4 us vs 117.9 us) recorded in `architecture/interpreter-perf-fib.md`.

## [2026-12-07] ingest | Dynamic opcode profile of drm

Added the drm `BHL_OPCODE_STATS` breakdown and its conclusion (glue workload, no register VM) to `architecture/interpreter-perf-fib.md`.

## [2026-12-08] ingest | Time profile of drm

Added the drm `BHL_PROFILER` breakdown (79% of script-side time is inside natives) to `architecture/interpreter-perf-fib.md`.

## [2026-12-11] ingest | Binary format, version 3

New page `architecture/binary-format.md`: the bundle and module layouts after the format
rework (`1e671d51`), the "append a field to a counted record" rule, the table of what needs
a `FORMAT_VERSION` bump, and the gotchas (seekable writer, `BeginJump` for nested reads,
append only). Also records what was considered and dropped: trailing sections, a critical
flag, a minor version, and a per-module runtime level.

## [2026-12-19] update | Named bindings dropped

`architecture/cs-bindings-caching.md`: the `cs_bindings.declared` cache is gone with
`[BhlBinding]`; only the per-instance parse memo is left. `architecture/binary-format.md`:
the header's `required_bindings` is kept for the format's sake and always empty.

## [2026-12-19] update | Natives fingerprint in the header

`architecture/binary-format.md`: the header ends with `attrs_indexed` and the new
`natives_fingerprint` (appended fields, no format bump).

## [2026-12-24] update | Func ptr callee slot rejected, handler review

`architecture/interpreter-perf-fib.md`: the Lua-style callee slot for `CallFuncPtr`
with the `bench/bench_func_ptr.cs` numbers that rejected it, and a read-only list of
per-handler inefficiencies (no scalar path for captured vars is the first). The field
read one is fixed, with its `bench/bench_field.cs` numbers, and so is the double copy
of a store (`bench/bench_store.cs`). `GetRefScalar` added for captured scalars
(`bench/bench_captured.cs`), its write twin measured and dropped. `is`/`as` take one
set lookup (`bench/bench_type_check.cs`). `ValStack.Reserve` doubles
(`bench/bench_stack.cs`); the direct call of the default map comparer measured nothing.
A script class keeps its instance defaults (`bench/bench_new.cs`), an instance holds
its fields only, no slots for methods.

## [2026-12-24] update | Binary format page is of version 4
A function stores `module_idx` and a loaded module places it by that (the loader does not
recompute the order of the indexes), a namespace stores a 0/1 flag of a linked shadow;
`CompileCacheBlob.VERSION` is 5.

## [2026-12-24] update | Binary format page is of version 5
Type references are written parts first and read in order: no offsets, no jumps in a reader.
`CompileCacheBlob.VERSION` is 6.

## [2026-12-30] update | Bindings caching page: natives are referenced by index
Only native types are referenced by name; functions and class members go by position.

## [2026-12-30] update | Binary format page is of version 6
`init_func_idx` is an index among the functions of a module: the one among its symbols counted
linked namespaces, which are not stored. The header has no `required_bindings`. `CompileCacheBlob.VERSION` is 7.

## [2026-12-30] update | Binary format page is of version 7
A module lists the native functions it uses (`native_funcs`), `CallGlobNative` is merged into
`CallNative`. It lists the imported script functions too (`imported_funcs`), `indirect_calls` is gone.
`CompileCacheBlob.VERSION` is 11.
