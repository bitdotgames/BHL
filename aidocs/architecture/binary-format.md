# Binary format of compiled files (version 7)

Describes the `.bhc` bundle and the module stream inside it, as of format version 7
(2026-12-30; 6 had no `native_funcs`, no `imported_funcs` and a separate opcode for global natives, 5 also the index of `init` among the symbols of the module and
`required_bindings` in the header, 4 also a table of type references in another order with offsets into it, 3 also
no `module_idx` of a function and other opcodes). `v3.0.0-beta48` wrote an earlier form of format 3 under the same number and
is not compatible with what is described here. Answers "how is X stored", "can I add a
field without breaking old runtimes" and "do I need to bump the version". On any conflict
the code wins; re-verify before acting.

## The one rule

Every structure is a **record**: a MsgPack array which carries its number of fields.

- A reader **skips** trailing fields it doesn't know about.
- A reader **keeps the default** for a field the data doesn't have.

So a field appended to the end of a record is not a breaking change in either direction.
Anything else is: see [When to bump](#when-to-bump-format_version).

Where it lives, all in `src/vm/marshall/msgpack.cs`:

- `MsgPackDataWriter.BeginContainer(-1)` writes a placeholder `array16` header
  (`dc 00 00`), counts what is written inside, and `EndContainer()` seeks back and patches
  the count in. `BeginContainer(n)` with a known size writes a normal array header and
  throws if a different number of items follows.
- `MsgPackDataReader.AtContainerEnd()` makes every `ReadXxx` a no-op once the record's
  fields are used up, and `EndContainer()` skips whatever is left.
- `Marshall.Sync<T>(ctx, ref T)` and `Marshall.SyncGeneric` wrap each object in such a
  record, so every `Sync` method gets this for free.

## Bundle file (`.bhc`)

The layout is described once, by the `Sync` methods of `ModuleLoader.Header`, `Blob` and
`Entry` (`src/vm/loader.cs`). `CompilationExecutor.WriteCompilationResultToFile`
(`src/front/executor.cs`) fills a `Header` and writes it, `ModuleLoader.Init` reads one.

```
u8      FORMAT_VERSION
record  header {
  array  blobs [
    record {
      i64  offset          // from the end of the header
      i32  stored_len      // bytes in the file
      u8   codec           // ModuleLoader.CODEC_RAW = 0, CODEC_LZ4 = 1
      i32  unpacked_len    // equals stored_len for raw
    }
  ]
  array  modules [
    record {
      str  name
      i32  blob            // index into blobs
      i32  offset          // inside the unpacked blob
      i32  len             // length of the module stream
    }
  ]
  bool attrs_indexed        // Entry.attrs are written
  u32  natives_fingerprint  // Types.NativesFingerprint() of the compile, 0 if not recorded; compared by ModuleLoader
}
bytes   blob data, back to back, in the order of the blobs table
```

A module is always "blob, offset, length", and there is one load path
(`ModuleLoader.Load`). The project's `module_fmt` only decides how the writer packs blobs:

| `module_fmt` | Blobs |
|---|---|
| `FMT_BIN` | one raw blob per module |
| `FMT_LZ4` | one lz4 blob per module |
| `FMT_LZ4_CHUNKED` | several modules per lz4 blob, cut by `lz4_chunk_size` |

A blob shared by several modules is unpacked once and kept for the loader's lifetime
(`Blob.unpacked`); a blob with a single module is unpacked into a pooled buffer each time.

`bhl dump` (`taskman/tasks.dump.cs`) reads the header through `ModuleLoader.Entries` and
`ModuleLoader.Blobs`.

## Module stream

The layout is described once, by `ModuleDeclared.Stored.Sync` (`src/vm/module_declared.cs`);
`ToStream` fills a `Stored` and writes it, `FromStream` reads one. Also what the compile cache stores per file, so it is read
outside of a bundle too.

```
u8      FORMAT_VERSION
record  module {
  str    name
  str    file_path
  i32    init_func_idx              // by module_idx of a function, -1 if there is none
  array  imports [ str ]
  raw    type_refs                  // MsgPack: array of type references
  raw    symbols                    // MsgPack: the module's namespace
  raw    initcode                   // empty if none
  raw    bytecode                   // empty if none
  array  constants [ record { u8 type, f64 num | str str } ]   // str only for STR
  i32    total_gvars_num
  i32    local_gvars_num
  array  line_ips  [ i32 ]          // line table, two parallel arrays
  array  line_nums [ i32 ]
  array  local_var_table [          // empty without debug info
    record { i32 func_ip, array slots [ record { i32 slot, str name } ] }
  ]
  array  native_funcs [             // each native function used, CallNative and GetFuncNativePtr refer to it by index
    record {
      i32  module_idx               // 0 is the global module, else imports[module_idx - 1]
      i32  func_idx                 // in nfunc_index of that module
    }
  ]
  array  imported_funcs [           // each script function of another module used, Call and GetFuncPtr refer to it
    record {
      i32  import_idx               // in imports
      i32  func_idx                 // by module_idx of a function
      u32  hash                     // ImportedFuncIdx.GetHash: finds it if the index is of another version
    }
  ]
}
```

Debug information:

- The line table is always written: runtime error traces need it.
- `local_var_table` is filled only when `CompileConf.add_debug_info` is on; otherwise it is
  an empty array (the single byte `90`) and reads back as `null` (`LocalVarTable.Sync` in
  `src/vm/compiled.cs`).
- Both are inline, so debug info can't be stripped from a compiled file and is always read
  on load.

## Symbols and type references

`symbols` is the module's `Namespace` serialized by its `Sync`; `type_refs` is an array of
`ProxyType`, addressed from symbols by index (`Marshall.SyncTypeRef`). An entry refers only
to entries before it: `TypeRefIndex.Index` adds what a composed type is made of first, and a
named type, stored as a path alone, before its members. So the array is read once, in order
(`Marshall.ReadTypeRefs`).

```
object     = record { u32 class_id, ...fields of that class }
null       = record { }              // no fields, one byte

namespace  { name, members, is_linked_shadow (a number, 0 or 1) }
function   { name, attribs, signature, scope_idx, members,
             local_vars_num, default_args_num, ip_addr, attrs, module_idx }
class      { name, super_class (type ref), members, implements, attrs }
interface  { name, inherits, members, attrs }
enum       { name, members, attrs }
variable   { name, type (type ref), scope_idx, attrs, ...fields of the subclass }

type ref   = record { bool is_ephemeral, object | array path [ str ] }
attrs      = array [ record { str name, array args [ constant record ] } ]
```

Class ids are the `CLASS_ID` constants, resolved by `SymbolFactory`
(`src/vm/symbol/factory.cs`). Native symbols are not persisted at all. Attributes
(`Symbol.attrs`, see `docs/csharp-bindings.md`) are written with the symbol they are on by the
`Marshall.Sync(ctx, ref List<T>)` overload, which reads an empty list back as `null`; an
empty list costs one byte.

## When to bump `FORMAT_VERSION`

`ModuleDeclared.FORMAT_VERSION` is the only version there is. It is written at the start
of a bundle and at the start of every module, and both readers require an exact match.

| Change | Bump? |
|---|---|
| New passive data appended to a record (a symbol field, debug data, a header field) | No |
| New or changed opcode, operand size, or meaning of existing bytecode | Yes: an old runtime would load the module and fail later |
| Reordering, removing or retyping an existing field | Yes |
| New class id | Judgment: an old reader fails at load by itself, but only on modules which use it and with a "bad class id" error |

The compile cache has its own `CompileCacheBlob.VERSION` (`src/front/cache_blob.cs`): bump
that one too whenever module bytes change shape, since cached module bytes are copied into
bundles as they are.

## Gotchas

- **Append only.** A new field goes to the very end of its record. With `Sync` methods
  that call `base.Sync` first, a base class can't get a new field without shifting the
  derived ones.
- **The writer needs a seekable stream**, because counts are patched in afterwards. The
  bundle header is built in a `MemoryStream` and copied to the file, as patching thousands
  of records on a `FileStream` flushes on every seek.
- **`ReadRawBegin` leaves the length untouched if the field is missing**, so initialize it
  to zero and treat zero as "nothing".
- **A record holds at most 65535 fields**; the writer throws past that.
- **A default must mean "absent".** A missing trailing field reads as whatever the variable
  held, so a new field needs a default an old file can live with.

## Why it is this way

Decided 2026-12-11, while attributes were being added.

- Before version 3 objects were written with an unspecified size (a literal `-1` and no
  count), so nothing could be added to a symbol without a break. Attributes first went into
  an optional trailing section of the module, found by scope path and member index.
- Trailing sections with a marker and a length, a "critical" flag on a section and a
  major/minor version were considered and dropped once counted records worked: one
  mechanism covers symbols, the module and the bundle header.
- Two versions (`COMPILE_FMT` for the bundle, `STREAM_VERSION` for a module) were merged,
  because nobody could say which one a bytecode change should bump.
- Not done: a per-module "needs runtime level N" number, which would let a new opcode
  break only the modules that use it. It needs the compiler to track feature usage per
  module, and old readers must already have the check, so it can only arrive with a bump.

Measured on a synthetic 3000-module project (one run, not a benchmark suite):

| `module_fmt` | Version 2 | Version 3 |
|---|---|---|
| `FMT_BIN` | 5.10 MB | 3.20 MB |
| `FMT_LZ4` | 2.81 MB | 2.55 MB |
| `FMT_LZ4_CHUNKED` | 339 KB | 307 KB |

Most of the uncompressed drop is three buffers per module (type refs, symbols, constants)
that used to be written at their allocated capacity. Loading all 3000 modules took the
same time within noise. In that run LZ4 loading was 3 to 5 times slower than uncompressed
in both versions; not investigated.

The tests which pin the rule: `TestFieldsFromNewerVersionAreSkipped`,
`TestFieldsMissingInOlderVersionKeepDefaults`, `TestModuleWithFieldFromNewerVersion`,
`TestModuleWithoutFieldAddedLater`, `TestModuleOfOtherVersionIsRejected` in
`tests/test_marshall.cs`.

Related: [default arguments limit](default-args-limit.md), a change that was deferred
because it needs a version bump.
