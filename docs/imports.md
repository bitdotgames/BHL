# Imports in BHL

```bhl
import "mymodule"
import "./math"          // relative to current file
import "../utils/math"   // relative to current file
import "core/logging"    // resolved via include paths
import ":std:io"         // a native module, see below
```

## Native modules

A name starting with `:` is a native module, one registered from C# rather than loaded from a `.bhl`
file: `:std`, `:std:io`, `:std:symbols`. Such a name is looked up among the native modules only and
any other name among the files only, so neither shadows the other: `import "std"` is the file
`std.bhl`, `import ":std"` is BHL's own module.

The rest of the name says whose module it is. A name of one word belongs to BHL itself (`:std`,
and `:unity` of UnityBHL), anyone else's starts with a vendor: `:bitgames:reflect`. The namespace
a module defines follows its name - `:std:io` is `std.io`, `:bitgames:reflect` is
`bitgames.reflect` - which `using` shortens:

```bhl
import ":bitgames:reflect"
using bitgames

var type = reflect.TypeOf("Game.Unit")
```

In C# the name is given to `ModuleDeclared`; `Types.RegisterModule` rejects one without the colon.

Imports must appear at the top level of the file. A self-import is silently ignored; importing
the same module twice is an error (`already imported 'x'`).

An import makes a module's namespaces reachable by their full path. To refer to their members
without that prefix, see [`using`](namespaces.md#the-using-directive).

## Module initialization

A module may define an optional `init()` function that runs automatically once when the module is first imported:

```bhl
// config.bhl
func init() {
    setupConfig()
}

// main.bhl
import "config"  // config.init() runs here
```

Initialization order follows import dependencies — imported module's `init()` runs before the importer's `init()`.
