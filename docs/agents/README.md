# MesenCE knowledge base for AI agents

MesenCE is a multi-console emulator (NES, SNES, Game Boy / Color, GBA, PC Engine, SMS / Game Gear, WonderSwan) with a debugger,
Lua scripting and a built-in **MCP server**. This knowledge base is written for agents that drive it: through MCP tools, by writing
Lua scripts, or by reading the source. Everything is plain markdown; the same pages are available as files in `docs/agents/`,
through the MCP tools `read_doc` / `search_docs`, and as MCP resources `mesen://docs/<path>`.

## Where to look

| You want to... | Read |
|---|---|
| Know what a tool does and which arguments it takes | [reference/mcp-tools.md](reference/mcp-tools.md) (every tool, generated) |
| Do a typical job (find a variable, trace a routine, playtest, hunt text...) | [recipes.md](recipes.md) |
| Write a Lua script (callbacks, drawing, memory access) | [lua-guide.md](lua-guide.md), then [reference/lua-api.md](reference/lua-api.md) (every function and enum) |
| Emulate the FC-LINK cable between two Famicoms (or write a game that uses it) | [fc-link.md](fc-link.md) |
| Write a breakpoint condition or `evaluate` expression | [expressions.md](expressions.md), tokens per CPU in [reference/expression-tokens.md](reference/expression-tokens.md) |
| Know a console's memory map, registers, memory type names | `consoles/nes.md`, `snes.md`, `gb.md`, `gba.md`, `pce.md`, `sms.md`, `ws.md` |
| Connect a client / start the server | `MCP.md` in the repository root |

Search instead of reading everything: `search_docs {query: "addMemoryCallback"}`, then `read_doc {path, section}`.

## Ten rules that save time

1. **The emulator is paused between calls.** Time only passes in `run_frames`, `set_input`, `run_until`, `run_until_break`, `step` or after `resume`. Reading memory never advances the game.
2. **Load a ROM first** (`load_rom {path}`); almost every other tool fails with "no ROM loaded" otherwise. `get_status` tells the console, CPUs and whether the debugger is running.
3. **Two kinds of speed.** Playing and inspecting RAM (`read_memory`, `write_memory`, `set_input`, `run_frames`, `run_until`, `memory_search_*`, `search_bytes`, snapshots, screenshots, state slots, watch) is fast and does **not** start the debugger. Disassembly, breakpoints, stepping, tracing, labels, `evaluate`, CPU registers and **Lua** start the debugger on demand; emulation is then slower. Prefer the fast tools when they are enough.
4. **Pick the right memory type.** Each console has a CPU address space (`NesMemory`, `SnesMemory`...: mirrors, registers, banked ROM) and raw regions (`NesInternalRam`, `SnesWorkRam`, `GbHighRam`, `NesPrgRom`...). Search and diff RAM through the raw region; use the CPU space for what the CPU sees. `list_memory_types` shows what exists; per-console pages explain each.
5. **Find values by changing them.** `memory_search_start` -> do something in the game -> `memory_search_filter` (changed/unchanged/increased/decreased/eq) repeated until few candidates remain. For "which byte changed between two moments" use `memory_snapshot` twice and `memory_diff`. For "what writes here" use a write breakpoint or `get_access_counts`.
6. **Watch instead of polling.** `set_watch` adds named memory values to every status reply of run/input tools, so one call shows the effect of an action.
7. **Many steps, one call.** `set_input` with a `sequence`, `run_until` with conditions, `run_frames` with `capture_every` (grid of screenshots) and `batch` (several tools in one request) avoid round trips. Pictures cost tokens: use `scale`/`crop` on `screenshot`, or `get_screen_text` / `get_screen_hash` when the picture is not needed.
8. **Long calls are bounded.** `run_frames`, `run_until`, `set_input` stop after `max_ms` (default 50000) with `stopped_by: "timeout"` and `frames_run`; call again to continue. They report progress when the client sends a `progressToken`.
9. **Save before risky moves.** `save_state {slot}` / `load_state {slot}` keep states in memory (up to 64 slots); a ROM load clears them. Use `path` for files that must survive.
10. **Numbers.** Addresses may be numbers or strings: `4096`, `"0x1000"`, `"$1000"`. Lua and the debugger use the same hex notation as assembly (`$C000`, `0xC000`); memory bytes are returned as hex text.

## Mental model

```
MCP client  <--JSON-RPC-->  MesenCE MCP server (headless --mcp / --mcp-http, or inside the GUI)
                                |-- emulation core (C++): CPUs, PPUs, memory, save states, movies
                                |-- debugger (started lazily): breakpoints, trace, labels, Lua scripts
```

- **Consoles / CPUs.** `get_status` returns `console` and `cpus`. Multi-CPU consoles (SNES: `Snes`, `Spc`, plus coprocessors; Super Game Boy) take a `cpu` argument on debugger tools; the default is the main CPU.
- **Labels** name addresses (`set_label`, `import_labels`, `get_labels`) and work in expressions and breakpoints. Files use the Mesen label format (`.mlb`).
- **Frames and determinism.** `run_frames` is exact; the same input from the same state gives the same result, which makes `save_state` + retries reliable.
- **Lua** (`run_lua`) runs on the emulation thread with the full API (`emu.read`, callbacks, drawing). `keep=true` leaves the script loaded so its callbacks keep firing while frames run; read output with `get_script_log`, unload with `remove_script`.

## First five calls

1. `load_rom {"path": "C:\\games\\game.nes"}` - returns console, CPUs, ROM format.
2. `list_memory_types` - names and sizes of every readable region.
3. `screenshot {"scale": 0.5}` or `get_screen_text` - see the game.
4. `set_input {"buttons": ["start"], "frames": 2}` then `run_frames {"frames": 60}` - get past the title screen.
5. `memory_search_start {"type": "NesInternalRam"}` (or the console's work RAM) - begin hunting a variable; see [recipes.md](recipes.md).

## Conventions in these pages

- `snake_case` names are MCP tools and their arguments; `emu.camelCase` are Lua functions; `PascalCase` words such as `NesInternalRam` are memory types; `$C000` / `0xC000` are addresses.
- Pages under `reference/` and the "Generated facts" block of each console page are generated from the emulator itself by `docs/agents/tools/Generate-AgentDocs.ps1` and checked by the test suite. The other text is handwritten.
