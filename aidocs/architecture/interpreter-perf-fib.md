# Where the interpreter's time goes (fib vs C#)

Answers "why is BHL fib ~100x slower than C#, and what can be done?" —
investigated 2026-12-04 on .NET 8 / Apple M4 (CoreCLR JIT, **not** IL2CPP).
Nothing was merged; numbers are from a Stopwatch harness that reproduces
`bench/bench_fib.cs` (`fib(15)`, 1973 calls). On any conflict the code wins.

## Cost model

- `fib(15)` runs **~28,000 opcode dispatches**: 19 per non-leaf call, 11 for
  `fib(1)`, 7 for `fib(0)` (each count includes the extra loop iteration that
  handles `EXIT_FRAME_IP` after `Return`).
- Baseline 123 us => **~4.4 ns (~19 cycles) per dispatch**. JIT listings show
  ~50 instructions in the loop (`ExecState.Execute`/`ExecuteOnce`,
  `src/vm/vm.exec.cs`) plus 30-45 in a simple handler. It is plain instruction
  count, not one pathological thing.
- C# does a whole call in ~0.5 ns, so a 100x gap is ~14 dispatches x ~4 ns.

## Profile (macOS `sample`, clusters of JIT addresses)

| share | what |
|---|---|
| ~37% | the dispatch loop itself |
| ~24% | **GC write barrier** (`JIT_CheckedWriteBarrier`, identified by disassembling the stub) |
| rest | opcode handlers |

The barrier fires on every reference stored into a heap array slot: `Val.type`
in `GetVarScalar`/`Constant`/`EqualScalar`, the three refs `Frame.Init` copies
(`module`, `constants`, `type_refs`) plus `frame.locals` per call, and the
full 56-byte `Val` copy in `Frame.ReturnVars` (`src/vm/vm.frame.cs`). All of
it for integers.

## Experiments

| change | fib(15) | note |
|---|---|---|
| baseline | 123 us | |
| skip a ref store when the slot already holds that ref (`if(v.type != t) v.type = t`), scalar-only copy in `ReturnVars` | 110 us | barrier 24% -> 7% of samples |
| + tight inner loop (cache region/frame/bytecode, re-enter slow path only when `regions_count`/`coroutine`/`status` change) | 100 us | all 1721 tests pass |
| + frame exit done inside `Return` | no gain | still leaves the inner loop |
| `BHL_USE_OPCODE_SWITCH` | **1400 us** | 12x slower on CoreCLR: one giant method the JIT won't optimize |

## What is left

- **Fewer dispatches** is the only lever with a 2x in it. Fusing
  `GetVarScalar+Constant+EqualScalar+JumpZ` and `GetVarScalar+Constant+Sub`
  takes a non-leaf call from 19 dispatches to 9 (28k -> ~13k overall).
  Estimated, not built: needs new opcodes and a compiler peephole, i.e. a
  bytecode format change.
- Per-handler trims: `ValStack.Push` growth check on every push, two
  bounds-checked `vals[...]` accesses per operand, `frame.locals.vals` double
  indirection, `Constant` switching on `cn.type` at run time (596 bytes of
  code for what is usually "push an int").
- None of this closes the gap to C#; only compiling to IL/C# does.

## Register VM spike (fib only)

`bench/bench_fib_reg.cs` is a hand-assembled register VM that runs fib and
nothing else (`FibonacciBHLRegSpike` in `bench/bench_fib.cs`). It keeps `Val`
slots, function pointer dispatch, ip/base in memory, per-op loop checks and
unconditional type writes, so the delta is the encoding. BenchmarkDotNet,
2026-12-04: **39.4 us against 117.9 us for the VM (3.0x), 37x C#**. Dispatches
drop 28k -> ~10.5k; cost per dispatch stays ~3.7 ns. It has no regions, defers,
refcount release on frame exit or per-call module refs, so a real one lands
somewhat above that. drm's static opcode mix (constants into native calls)
would gain far less than fib.

## Dynamic opcode profile of a real project (drm)

A `BHL_OPCODE_STATS` dump from a drm run, 2026-12-07: 527,394 opcodes. At the
~4.4 ns per dispatch measured on CoreCLR that is ~2.3 ms of dispatch for the
whole capture. The capture was ~1 minute of play: ~8.8k opcodes per second,
~150 per frame at 60 fps, under a microsecond of dispatch per frame.

| Group | Share | Opcodes |
|---|---|---|
| Closures and captured vars | 22.6% | `GetRef` 8.9, `SetUpval` 4.4, `MakeRef` 4.1, `GetRefAttr` 2.4, `SetRef` 1.5, `GetFuncIpPtr` 1.3 |
| Branching | 16.3% | `JumpZ` 8.0, `Jump` 3.6, `UnaryNot` 2.9, `JumpPeekZ/NZ` 1.7 |
| Native calls | 14.3% | `CallGlobNative` 9.2, `CallVarMethodNative` 4.7 |
| Plain locals | 18.2% | `GetVar` 9.5, `GetVarScalar` 4.1, `SetVar` 2.7, `SetVarScalar` 1.9 |
| Constants | 8.6% | static share was 20.7% |
| Arithmetic | 1.2% | `Add`, `Sub`, `Mul`, `Div`, `Inc`, `UnaryNeg` |

- The workload is glue: ~16k frame entries of ~33 opcodes each, branching on
  the results of native calls. fib's arithmetic-on-locals pattern, the thing
  a register VM speeds up 3x, is ~1% here.
- 7,033 lambdas created (`GetFuncIpPtr`), 3.3 captures each, each a pooled
  `FuncPtr` plus a `ValRef` per by-ref capture, and every read of a captured
  var is a `GetRef` (indirection + retain).
- Best single fusion is `UnaryNot JumpZ` -> a `JumpNZ` (2.4% of dispatches);
  the top five pairs together stay under ~13%.

A second capture the same day (437,709 opcodes over 59.3 s since `Reset`,
7.4k/s) has the same shape: closures 24.1%, locals 19.1%, branching 13.9%,
natives 12.8%, constants 8.6%, arithmetic 1.2%; 6,539 lambdas, ~28 opcodes
per frame entry.

Conclusion: no register VM, no fused-opcode pass for this workload. If script
time shows up in a profiler, look at native call cost and closure creation
first.

## Time profile of drm (`BHL_PROFILER`)

A `ProfilerStats` dump over 52.0 s of play, 2026-12-08, top 50 rows by self
time: ~728 ms in total, ~1.4% of wall time, ~0.23 ms per frame at 60 fps.

| Kind | Self ms | Share |
|---|---|---|
| native calls | ~578 | 79% |
| coroutine ticks (`ParalBlock` 65, `ParalAllBlock` 4.5, task 7) | ~77 | 11% |
| script functions | ~73 | 10% |

- The cost is in the C# natives: `M3FindTargetDrone` 87 ms (370 us a call),
  `VFXCreate` 64 ms, `AnimPlay` 49 ms over 19k calls, `M3RainbowReplaceChip`
  34 ms (870 us a call).
- Single calls of 8-21 ms (`UIOpen`, `LM3UISkipM3Rewarding`, `UIDestroyFText`,
  `LM3UIShowLevelSuccessWindow`) are frame hitches the averages hide.
- Script self time is inflated by the profiler's own per-sample cost landing
  in the parent, so 73 ms is an upper bound; it does not match the ~2 ms
  dispatch estimate above and the two were not reconciled (different runtime,
  frame setup and profiler overhead all contribute).
- The one script hotspot is `lambda@m3/rules.bhl:30`: 20.9 ms self in 114 ticks.

## Lua-style callee slot for `CallFuncPtr` (rejected)

Tried 2026-12-23/24: leave the func ptr under the args, let the frame exit
reclaim its slot, drop `CallFuncPtrInv`. Built, all tests passed, reverted.
`bench/bench_func_ptr.cs` (`BenchFuncPtrCall`, 1000 calls per loop, two runs a
side, us):

| case | baseline | callee slot |
|---|---|---|
| `DirectCall` | 63.2 / 64.6 | 65.3 / 65.2 |
| `PtrVar` `fn(1)` | 75.6 / 74.6 | 74.4 / 73.4 |
| `PtrField` `h.cb(1)` | 86.0 / 85.0 | 84.2 / 83.7 |
| `PtrField3` | 95.3 / 99.2 | 108.6 / 93.1 |
| `NativePtrVar` | 56.8 / 56.7 | 61.6 / 76.3 |

Script ptr calls move 1-2 ns, inside the noise; every frame exit pays a store
and a subtract; a native has no frame to reclaim the slot, so a native ptr in a
var gains the arg shift it did not have. The shift `CallFuncPtrInv` does is too
cheap to restructure frame exit for.

## Handler review (read, not measured)

A read of every handler in `src/vm/vm.exec.cs`, 2026-12-24. Shares are the drm
opcode profile above. Nothing here was built or timed unless it says so.

- **No scalar read for captured vars** (fixed 2026-12-24): `GetRefScalar`
  copies `type` and `num` only, for a captured local or a `ref` param of a
  scalar type. `bench/bench_captured.cs`: ~1.5 ns a read, which was the whole
  gap to a plain local (the 8.9% share made it look bigger than it was); a loop
  in a lambda with two captured reads went 49 -> 45 us. A `SetRefScalar` was
  built too and dropped: no gain measured, and a declaration would still need
  the full `SetRef` to clear what the slot held.
- **Unconditional `type` stores** in `LT`/`LTE`/`GT`/`GTE`/`EqualScalar`/
  `EqualString`/`GetVarScalar`/`SetVarScalar`/`Constant`: the measured
  skip-if-same experiment above (123 -> 110 us) was never merged.
- **Field reads copied the value four times** (fixed 2026-12-24): the getter
  now writes into the pushed stack slot in `GetVarAttr`/`GetRefAttr`/
  `GetGVarAttr`, and `FieldSymbolScript.Getter` casts to `ValList` instead of
  `IList<Val>`. `bench/bench_field.cs`: a local `p.x` went from ~8.5 to ~5.3 ns
  over the loop. Left: `obj` still goes into the getter by value (the
  `FieldGetter` signature is the bindings' API), `GetAttr` still uses a temp
  (its slot holds the instance), and `ValList` still wraps a `List<Val>`.
- **`Pop(out v)` then assign copied twice** (fixed 2026-12-24): `SetVar`,
  `SetGVar`, `SetRef`, the five field setters, `MapIdx` and `MapIdxW` now work
  on the stack slot. `bench/bench_store.cs`: 1-2.5 ns a store for `SetVar`,
  `SetGVar`, a field set and a map read; `SetRef` stayed inside the noise.
  `ArrIdxW` was tried and left as it was, no measurable gain.
- **`CallGlobNative`** (9.2%) walked `vm.types.module.nfunc_index[idx]`: four
  dependent loads and a `List<T>` indexer for a table fixed at load time.
  Replaced 2026-12-30 by `CallNative`, for imported natives as well: it reads
  `frame.module._natives[idx]`, filled in `Module.Setup`. A prototype of such a
  table took ~0.8 ns off a ~9 ns call (`bench/bench_natives.cs`).
- **`is`/`as` did a superset check** (fixed 2026-12-24): `Types.Is` ended in
  `tset.IsSupersetOf(dset)`; a related-types set holds the whole set of every
  type in it, so it is now `tset.Contains(dest)`. `bench/bench_type_check.cs`:
  a check against a base class, an interface or a miss went from ~38 to ~23 ns
  over the loop; the exact class never reaches the set and stays at ~11.5 ns
  (a reference check before the virtual `Equals` there is untried).
- **`ValStack.Reserve` grew by the exact amount** (fixed 2026-12-24): it now
  at least doubles, as `Push` does. `bench/bench_stack.cs`, a cold 32-slot
  stack taking frames of 4 slots: 16 frames 835 -> 157 ns, 500 frames
  2.3 ms -> 20 us. A one-time cost per stack, fibers are pooled. With it,
  `FuncPtr.InitFrame` passes `Reserve` a count above `sp`, not an absolute
  index (it over-reserved by about `sp`).
- **`New` on a script class worked out every slot's default per instance**
  (fixed 2026-12-24): `ClassSymbolScript` builds the defaults once and copies
  them; a field of a native class with a `default_init` is still made per
  instance. `bench/bench_new.cs`, create and drop: 2 fields 37 -> 31 ns,
  8 fields 82 -> 61 ns, 2 fields with 8 methods 94 -> 80 ns.
- **An instance of a script class had a slot per member, methods and static
  fields included** (fixed 2026-12-24): it holds its fields only,
  `ClassSymbolScript._fields` lists them and `FieldSymbolScript._slot_idx` is
  the slot; `scope_idx` stays the index among the members, which is what the
  bytecode carries. A method cost ~6 ns per instance, about what a field
  costs: 2 fields with 8 methods 80 -> 28 ns, the same as 2 fields alone, and
  56 bytes less per method. Field reads did not move (`bench/bench_field.cs`).
  Host code which indexes the `ValList` of an instance must use `_slot_idx`.
- **Named func ptrs** (`GetFuncLocalPtr`/`GetFuncPtr`/`GetFuncNativePtr`) take
  a pooled `FuncPtr` per reference though they never get upvals; with
  `indirect_calls` that is one per call.
- **Map keys** hash and compare through two interface calls
  (`Comparer` -> `DefaultComparer`) with `Types.IsScalar` on each. Calling the
  default one directly (sealed, behind a reference check) was measured
  2026-12-24 with `BenchStore.MapGet`/`MapSet`/`MapGetStr`: no difference,
  not applied.
- **Decided at run time, known at compile time**: `Constant`'s
  `switch(cn.type)`, `TypeCast`'s if-chain, `DeclVar`'s `InitDefaultVal`
  checks, and `CallMethod` looking a non-virtual target up through `self.type`.
- Nothing to trim in arithmetic, jumps, `Pop`, `Scope`, `Defer`, `DefArg`,
  `Inc`/`Dec`.

## Caveat: IL2CPP

Shipping builds are IL2CPP, where dispatch defaults to managed delegates
(`BHL_IL2CPP_FUNC_PTR` opts into `delegate*`) and the write barrier exists only
with incremental GC. The dispatch-count findings carry over; the barrier and
JIT-specific numbers need re-measuring there.
