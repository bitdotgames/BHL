# aidocs index

Catalog of all wiki pages, by category. See `aidocs/AGENTS.md` for the schema
and conventions. Empty categories below are placeholders — filled in as pages
get ingested.

## architecture/

- [Binary format of compiled files (version 3)](architecture/binary-format.md) — layout of a `.bhc` bundle and of a module, the counted-record rule that lets fields be appended without a break, when to bump `FORMAT_VERSION`, and why it ended up this way.
- [Why a function is capped at 26 default arguments](architecture/default-args-limit.md) — FuncArgsInfo's 32 bits, why lifting it is a bytecode format change, three options costed, and why it was left alone.
- [Caching the `.cs` bindings parser](architecture/cs-bindings-caching.md) — what's cached (the parse) and why `Register()` isn't: native symbols are NOT_PERSISTED by design, costed against the measured win.
- [Module identity and `inc_dirs`](architecture/module-identity.md) — how a file gets its module name, why positional naming forces a uniquely named directory per library (a `namespace` doesn't help), and how an included bhl.proj declaring a `name` fixes it.
- [Symbol/type system — known inconsistencies](architecture/symbol-type-consistency.md) — audit of symbol/type/scope: inheritance-cycle crash, a ProxyType race across compile threads, native-list equality, plus what's verified sound.
- [Where the interpreter's time goes (fib vs C#)](architecture/interpreter-perf-fib.md) — ~28k dispatches at ~4 ns each, 24% of it GC write barrier; what was measured (ref-store skipping, tight inner loop, switch dispatch 12x slower) and what's left; the rejected Lua-style `CallFuncPtr`; an unmeasured read of every handler.

## lsp/

_(none yet)_

## decisions/

_(none yet)_

## gotchas/

_(none yet)_

## testing/

_(none yet)_

## tooling/

_(none yet)_
