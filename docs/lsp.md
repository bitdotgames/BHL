# Visual Studio Code

See **[https://github.com/pachanga/BHL-VSCode](https://github.com/pachanga/BHL-VSCode)** for installation and setup.

## Language features

### Completions

- Symbols from the current file and all imported modules are suggested.
- Symbols from modules not yet imported are also offered; selecting them automatically inserts the required `import` line at the top of the file.
- Typing inside an `import "..."` string triggers module-name completions, listing all known modules that are not already imported.
- Typing `@` before a declaration suggests the attributes declared by the bindings, and only there.

### Import quick fixes

The server offers these as **code actions**, not automatically on save — you decide whether to accept them:

| Code action | Kind | Effect |
|---|---|---|
| **Add missing imports** | `quickfix` | Inserts the `import` for each unresolved symbol found in exactly one known module |
| **Organize imports** | `source.organizeImports` | Document-wide: adds every missing import *and* drops every unused one |

Editors can run them on save if you ask them to — in VS Code via
`"editor.codeActionsOnSave": { "source.organizeImports": "explicit" }`.

### Auto-reload on project changes

The server watches `bhl.proj` for changes. If you edit the project file (add source directories, change defines, update the bindings path) the server reloads the entire workspace automatically — no manual restart needed.

The server also watches every module's `dll` path declared under `bindings` in `bhl.proj`. If any bindings DLL is rebuilt on disk the server reloads automatically so the new C# types and functions are immediately visible. Bindings sources read without a build — `.bhl` scripts and C# sources without a `dll` (see [C# Bindings](csharp-bindings.md#reading-bindings-sources-without-compiling-them)) — are watched as well.

### Diagnostics and compilation timing

Every keystroke triggers an incremental recompile. Only the changed file and its direct importers are reprocessed; unrelated files keep their previous results. The recompile time is logged to the LSP output channel (`window/logMessage`) so you can track performance:

```
BHL: recompiled in 12ms
```

On startup:

```
BHL: 47 file(s) indexed in 340ms
```

After a reload (the `bhl.reload` command, a `bhl.proj` change or a rebuilt bindings DLL):

```
BHL: 47 file(s) reloaded in 340ms
```

### Available commands

| Command | Description |
|---|---|
| `bhl.reload` | Reload bindings and recompile the whole workspace |

---

# SublimeText

## Syntax file

First you have to setup a proper syntax which declares scope for .bhl files.

* Tools > Developer > New Syntax
* Add the following contents and name the file as **bhl.sublime-syntax**

```
%YAML 1.2
---
# http://www.sublimetext.com/docs/syntax.html

name: bhl
file_extensions:
  - bhl
scope: source.bhl

contexts:
  main: []
```

**Make sure** you can select bhl syntax in **View > Syntax** menu. You might need to restart an editor. Now you can proceed to LSP setup.

## LSP setup

* Press combination Win/Linux: ctrl+shift+p, Mac: cmd+shift+p
* Write: Install Package Control
* Select LSP package
* Restart Sublime
* Go To Settings > Package Settings > LSP > Settings

Add the following content to the file:

```
// Settings in here override those in "LSP/LSP.sublime-settings"
{
	"semantic_highlighting": true,

	"clients": {
		"bhlsp" : {
			"enabled": true,
			"command" : [
				"path/to/bhl/bhl",
				"lsp",
				"--log-file=/tmp/bhlsp.log"
			],
			"selector": "source.bhl"
		}
	}
}
```

## Project setup

You have to add the directory which contains **bhl.proj** file the to the Sublime project. So that it's
displayed as a separate entry in project's **FOLDERS** side bar.
Once the bhl LSP server starts via Sublime it will detect this directory and will be properly initialized.

# NeoVim

## Neovim 0.11+ (built-in LSP)

No plugins required. Add to your config:

```lua
vim.lsp.config("bhl", {
  cmd = { "/path/to/bhl", "lsp", "--log-file=/tmp/bhlsp.log" },
  filetypes = { "bhl" },
  root_markers = { "bhl.proj" },
})
vim.lsp.enable("bhl")

vim.filetype.add({ extension = { bhl = "bhl" } })
```

To force full rebuild on startup:

```lua
vim.env.BHL_REBUILD = 1
```

## Neovim (nvim-lspconfig)

Install `nvim-lspconfig`:

```
Plug 'neovim/nvim-lspconfig'
```

Configure LSP for bhl files:

```lua
local configs = require('lspconfig.configs')
if not configs.bhl then
  configs.bhl = {
    default_config = {
      cmd = { '/path/to/bhl', 'lsp', '--log-file=/tmp/bhlsp.log' },
      filetypes = { 'bhl' },
      root_dir = require('lspconfig.util').root_pattern('bhl.proj'),
      settings = {},
    },
  }
end
require('lspconfig').bhl.setup{}

vim.filetype.add({ extension = { bhl = "bhl" } })
```

## Optional: Telescope for LSP navigation

```lua
-- Plug 'nvim-lua/plenary.nvim'
-- Plug 'nvim-telescope/telescope.nvim'
vim.keymap.set('n', '<leader>r', '<cmd>Telescope lsp_references<CR>')
vim.keymap.set('n', '<leader>d', '<cmd>Telescope lsp_definitions<CR>')
```

## Project setup

Open Neovim from the directory containing your `bhl.proj` file, or ensure that directory is an ancestor of the files you edit. The LSP server uses `bhl.proj` as the root marker.

