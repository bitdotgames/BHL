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

## Caveat: IL2CPP

Shipping builds are IL2CPP, where dispatch defaults to managed delegates
(`BHL_IL2CPP_FUNC_PTR` opts into `delegate*`) and the write barrier exists only
with incremental GC. The dispatch-count findings carry over; the barrier and
JIT-specific numbers need re-measuring there.
