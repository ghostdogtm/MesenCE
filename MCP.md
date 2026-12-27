# MesenCE MCP server

MesenCE can be driven by AI agents through the [Model Context Protocol](https://modelcontextprotocol.io).
The server is hand-written JSON-RPC 2.0 (no reflection, NativeAOT friendly) and lives in `UI/Mcp/`.

Two modes: **headless** (no window, no audio/video/input) and **embedded in the GUI**.

## GUI mode

Open *Preferences > MCP*: enable the server, choose the port (default 8765), optionally set/generate an access token
and decide whether agents may change the emulation state ("Allow control" off hides `load_rom`, `pause`, `resume`,
`run_frames`, `reset`, `power_cycle`, `load_state`, `write_memory`, `set_input`, `run_until`, `step`, `run_until_break`).
The page shows the server status and the `claude mcp add --transport http ...` command. Settings are applied live
(HTTP only; stdio needs `--mcp`). In GUI mode breakpoints set by agents go through the debugger's `BreakpointManager`, so they
also appear in the debugger windows, and the debugger is started lazily on the first debug tool call.

## Starting it

| Mode | Command |
|------|---------|
| stdio (for Claude Code / Claude Desktop) | `Mesen.exe --mcp` |
| HTTP on loopback | `Mesen.exe --mcp-http[=PORT] [--mcp-token=SECRET]` (default port 8765, endpoint `http://127.0.0.1:PORT/mcp`) |

Claude Code:

```
claude mcp add mesen -- E:\silver\dev\MesenCE\bin\win-x64\Release\Mesen.exe --mcp
```

HTTP mode only accepts POST from loopback origins; if `--mcp-token` is given, requests must carry
`Authorization: Bearer SECRET`. Request bodies larger than 16 MB are rejected (413). In stdio mode stdout carries only protocol messages.

Run Mesen normally once first so the config / first-run setup exists in the home folder.

## Connecting agents

Any MCP client works; the server speaks stdio (`--mcp`) and Streamable HTTP (`--mcp-http`). Use the path of your own `Mesen.exe`.
With HTTP, start Mesen yourself (or enable MCP in Preferences > MCP) and point the client at `http://127.0.0.1:8765/mcp`.
`http://localhost:8765/mcp` works too (and `http://[::1]:8765/mcp` where IPv6 loopback is available). Protocol versions 2025-11-25, 2025-06-18, 2025-03-26 and 2024-11-05 are accepted.
Preferences > MCP has a client selector (Claude Code, Claude Desktop, Cursor, VS Code, Codex CLI, Gemini CLI) that shows a ready-to-paste snippet with your port and token, and a Copy button.
If a token is set (`--mcp-token=SECRET` or the Preferences field), the client must send `Authorization: Bearer SECRET`.
Formats below follow the clients' documentation (checked in December 2026); only Claude Code was run against this server.

**One-step setup (project configuration file).** Mesen can write the agent's configuration itself, merged with the servers already in the file:

```
Mesen.exe --mcp-install [folder] [--client claude-code|vscode|cursor|gemini] [--http [--port N] [--token SECRET]] [--name mesen] [--dry-run]
```

Without options it adds a stdio entry (`Mesen.exe --mcp`) to `.mcp.json` of the folder (default: the current folder), so the agent starts its own headless Mesen and nothing has to be running. `--http` points the entry at the server of a running Mesen instead. The files are `.mcp.json` (Claude Code), `.vscode/mcp.json`, `.cursor/mcp.json` and `.gemini/settings.json`. Other servers and keys in the file are kept (comments are not); an invalid file is never overwritten; running it twice changes nothing; `--dry-run` only prints. The same is available in Preferences > MCP ("Add to project..."). Start a new agent session in that folder afterwards; Claude Code asks once to approve the project server. Codex CLI and Claude Desktop keep one global file, so use the snippets below for them.

**Claude Code**

```
claude mcp add --transport stdio mesen -- E:\silver\dev\MesenCE\bin\win-x64\Release\Mesen.exe --mcp
claude mcp add --transport http mesen http://127.0.0.1:8765/mcp
claude mcp add --transport http mesen http://127.0.0.1:8765/mcp --header "Authorization: Bearer SECRET"
```

**Claude Desktop** (`claude_desktop_config.json`, stdio):

```json
{ "mcpServers": { "mesen": { "command": "E:\\silver\\dev\\MesenCE\\bin\\win-x64\\Release\\Mesen.exe", "args": ["--mcp"] } } }
```

**Cursor** (`.cursor/mcp.json` or `~/.cursor/mcp.json`):

```json
{ "mcpServers": {
    "mesen": { "url": "http://127.0.0.1:8765/mcp", "headers": { "Authorization": "Bearer ${env:MESEN_MCP_TOKEN}" } } } }
```

**VS Code** (`.vscode/mcp.json`; the root key is `servers` and `type` is required):

```json
{ "servers": { "mesen": { "type": "http", "url": "http://127.0.0.1:8765/mcp", "headers": { "Authorization": "Bearer SECRET" } } } }
```

**Codex CLI** (`~/.codex/config.toml`; the token is read from an environment variable, literal tokens are not accepted):

```toml
[mcp_servers.mesen]
command = "E:\\silver\\dev\\MesenCE\\bin\\win-x64\\Release\\Mesen.exe"
args = ["--mcp"]

# or over HTTP
[mcp_servers.mesen_http]
url = "http://127.0.0.1:8765/mcp"
bearer_token_env_var = "MESEN_MCP_TOKEN"
```

**Gemini CLI** (`~/.gemini/settings.json`; HTTP uses `httpUrl`, not `url`; header support was not confirmed, so prefer stdio or a server without a token):

```json
{ "mcpServers": { "mesen": { "command": "E:\\silver\\dev\\MesenCE\\bin\\win-x64\\Release\\Mesen.exe", "args": ["--mcp"] },
                  "mesen_http": { "httpUrl": "http://127.0.0.1:8765/mcp" } } }
```

Clients that read tool annotations (`readOnlyHint`, `destructiveHint`) can auto-approve the read-only tools and ask before
`load_rom`, `write_memory`, `reset`...

## Execution model

The emulator is **paused between tool calls** (about 0% CPU while the agent thinks). Emulation only advances
through `run_frames`, `set_input` (with `frames` or a `sequence`), `run_until`, `step`, `run_until_break` or an explicit `resume`.
`run_frames` runs at maximum speed (no frame limiter spin-wait) and pauses again exactly at the end of the Nth frame.
It leaves a fast-forward that was already on (hotkey, FDS fast-forward on load, `resume` with `max_speed`) as it was.
Headless mode disables run-ahead and rewind. The debugger is started lazily on the first tool that needs it (breakpoints,
disassembly, labels, Lua, CPU state, registers). Playing the game does not need it: `set_input`,
`list_memory_types` and `read_memory` / `write_memory` of console memory (`NesInternalRam`, `NesPrgRom`, `SnesWorkRam`, ...)
go through the core directly. So do the CPU address spaces of the main CPU (`NesMemory`, `SnesMemory`...) for RAM and mapped ROM: each
address is mapped to the memory behind it (mirrors and bank switching included). Registers (`$2002`), open bus, writes to ROM and other CPUs'
spaces fall back to the debugger. Without the debugger `run_frames` is roughly 2x faster on NES (~420 vs ~220 fps). Code executed before the debugger started is not marked `verified` by `disassemble`, and `get_status`
shows `debugger_active`.

## Documentation for agents

`docs/agents/` is a knowledge base written for AI agents (start at [docs/agents/README.md](docs/agents/README.md)): rules and mental model, step-by-step
recipes, a Lua scripting guide, the debugger expression syntax, one page per console (memory maps, register notes, memory type names) and
generated references (every MCP tool, every Lua function and enum with numeric values, expression tokens per CPU). The pages are embedded in the
executable and served by the MCP server: `read_doc {path, section?}`, `search_docs {query}` and the resources `mesen://docs` / `mesen://docs/<path>`
(they work without a loaded ROM). The `reference/` pages and the "Generated facts" block of each console page are produced from the emulator by
`docs\agents\tools\Generate-AgentDocs.ps1`; run it after changing tools, Lua API or expression tokens (the integration suite fails when they are stale).

## Tools

Emulation: `get_status` (also `debugger_active`, `max_speed`), `load_rom`, `pause`, `resume` (optional `max_speed`: turn
fast-forward on/off, it stays until changed), `run_frames`, `reset`, `power_cycle`, `screenshot` (PNG image),
`save_state` / `load_state` (a file `path`, or a named in-memory `slot`: up to 64 slots, cleared by `load_rom`; `list_state_slots`, `delete_state_slot`), `get_log`.

FC-LINK (link cable between two Famicoms, see [docs/agents/fc-link.md](docs/agents/fc-link.md)): `load_rom` takes `fc_link`
(`off`, `loopback`, `two_consoles`), `fc_link_offset` and `fc_link_master`; `get_link_status` shows both ends of the cable and a
trace of the line changes; `read_memory` takes `console: 2`; `set_input` port 1 drives the second console.

Input: `set_input` (`buttons`: a, b, x, y, l, r, up, down, left, right, select, start; `port`; `frames`). Names follow the
debugger's input overrides on every console (e.g. PC Engine: a = I, b = II, start = Run; SMS: start = Pause).
Instead of `buttons`, `sequence` takes up to 1000 steps `{buttons, frames, port}` that run one after another in a single call
(an empty `buttons` list = wait); all steps are validated before the first frame runs, and the buttons are released at the end.

Playing with conditions (no debugger needed): `set_watch` / `get_watch` / `clear_watch` keep a list of named values (`label`, or
`type` + `address`, `size` 1/2/4, `signed`) that is added as `watch` to every reply that returns the status (`run_frames`,
`set_input`, `run_until`, `pause`...). `run_until` runs at full speed until memory `conditions` hold (`op`: eq, ne, lt, gt, le, ge,
changed, unchanged, increased, decreased; `mode` any/all; `max_frames` is required; optional `buttons` held meanwhile) and reports
`stopped_by` (`condition` / `max_frames`), `frames_run` and the value of every condition. Conditions and watches accept raw memory types
(`NesInternalRam`, ...) and CPU address spaces (`NesMemory`, so labels from `.fns`/`.dbg` work; the address is mapped again on every read;
registers are rejected). `screen_changed: true` adds "the picture differs from the start" (hash of the raw frame buffer) as one more
condition, or works alone. For a condition written as a debugger expression use `set_breakpoint` with `condition` and `run_until_break`.

Finding addresses ("cheat finder"): `memory_search_start` (snapshot of a RAM type, `size` 1/2/4, `signed`), then play and call
`memory_search_filter` (`op` as above, `value`, `by` for an exact increase/decrease) until few candidates are left;
`memory_search_results` shows them with their last and current values. Typical loop: start, lose a life, filter `decreased` with
`by=1`, wait, filter `unchanged`, repeat. One search at a time; `load_rom` ends it.

Memory: `list_memory_types`, `read_memory` (hex, max 65536 bytes), `write_memory`. CPU address spaces such as `NesMemory`
are included next to the raw regions (`NesPrgRom`, `NesInternalRam`, ...); `memory_search_*` needs the raw RAM types.

Debugger: `evaluate`, `get_pc`, `get_cpu_state`, `disassemble`, `step` (step/over/out/cycle/scanline/frame/nmi/irq),
`set_breakpoint` / `remove_breakpoint` / `list_breakpoints` (types `r`, `w`, `x`, optional condition expression),
`run_until_break`, `get_callstack`. When a breakpoint stops execution, `run_until_break` / `step` report its `breakpoint_id`.
A label `assert(...)` comment that failed is reported as `"assert": true` with its `condition`. A breakpoint set in a
debugger window of the GUI is reported as `"breakpoint_id": null`.

PPU viewers: `get_palette`, `get_sprites` (optional `image`), `get_tilemap` (`layer`; PNG of the whole map plus scroll/size info). Work on all supported consoles.

Screen for agents without vision: `get_screen_text` (visible tile grid of a layer as hex rows, optional `.tbl` character table `tbl_path` for
a translated `text` array, visible sprites) and `get_screen_hash` (short hash of the picture; compare two hashes to see whether the screen
changed; no debugger). The tile grid is a tile *number* grid: games that draw text with a font in CHR need a .tbl that maps tile numbers to letters.

Profiler / CDL / ROM export: `get_profile` (per-function cycles, sort by exclusive/inclusive/calls/avg), `reset_profiler`, `get_cdl_stats`, `reset_cdl`, `save_cdl`, `load_cdl`, `save_rom` (full ROM or IPS patch, optional CDL stripping).

Event viewer: `get_events` lists register reads/writes (and IRQ/breakpoint events) of the current frame with scanline, cycle, PC, address, value, register name; filter by `type`, optionally include the previous frame.

Movies / cheats: `movie_record` (`from`: current_state or power_on), `movie_play`, `movie_stop`, `get_movie_state` (replaying the same input from power-on reproduces the same emulator state), `set_cheats` (codes as `Type:code`, or just the code for the console's Game Genie type; replaces all cheats, not saved to disk), `get_cheats`. `movie_record/play/stop` and `set_cheats` are hidden in the GUI when "Allow control" is off.

Trace / counters: `trace_start` (optional `cpu`, `condition`, `format`), `trace_stop`, `get_trace` (latest rows, oldest first), `clear_trace`, `reset_access_counts`, `get_access_counts` (read/write/exec counters of a memory type, most-accessed first). `trace_start/stop`, `clear_trace`, `reset_access_counts` are hidden in the GUI when "Allow control" is off.

Recording: `record_audio_start`/`record_audio_stop` (WAV), `record_video_start`/`record_video_stop` (AVI zmbv/cscd or GIF). Works headless and in the GUI; the audio length follows emulated time, so `run_frames` at maximum speed still produces a normal-length file. Hidden in the GUI when "Allow control" is off.

Labels: `set_label` (CPU address or raw `memory_type`), `get_labels`, `delete_label`, `export_labels` / `import_labels` (.mlb; `import_labels` also reads assembler symbol files: `.dbg` ca65/cc65, `.sym` WLA-DX/RGBDS/bass/PCEAS, `.fns` NESASM, `.cdb` SDCC, `.elf`, following the debugger's import rules, including its "reset labels on import" setting) — shown in the disassembly and usable in expressions.
Lua: `run_lua` (one-shot, returns the log; `keep=true` keeps callbacks alive during `run_frames`), `get_script_log`, `remove_script`.
In the GUI, `run_lua` and `remove_script` are hidden when "Allow control" is off (Lua can write memory).

Reverse engineering helpers: `search_bytes` finds a byte pattern (`"A9 ?? 8D 00 20"`, `??`/`*` = any byte) or text (ASCII, or encoded with `tbl_path`) in any
memory type and returns the addresses with context (a CPU address space range that includes registers starts the debugger; ROM/RAM types do not).
`memory_snapshot name=..` saves a region, `memory_diff name=..` lists the byte ranges that changed since then (or against another snapshot with `against`);
`list_snapshots`, `delete_snapshot`. Up to 16 snapshots / 32 MB, cleared by `load_rom`.
`run_frames` with `capture_every=N` returns one image: a grid of screenshots taken every N frames (`scale` default 0.5, `columns`, at most 36 tiles) to see motion in one call.

Progress and the default time limit: a call that carries `_meta.progressToken` gets `notifications/progress` while `run_frames`, `run_until`, `run_until_break`,
`set_input` or `batch` run (stdio: extra lines; HTTP: the reply becomes `text/event-stream` only if the client sends `Accept: text/event-stream`; otherwise plain JSON).
Many clients give up after about 60 s, so a long call without `max_ms` stops by itself after 50 s (`stopped_by: "timeout"`, just call again). Change it with
`--mcp-max-ms=N` or `MESEN_MCP_MAX_MS=N` (0 = unlimited); `max_ms: 0` removes the limit for one call.

Time limit and cancel: `run_frames`, `run_until` and `set_input` take `max_ms`; when it expires first, the emulator is paused and the reply has
`stopped_by: "timeout"` and `frames_run`. A client that sends `notifications/cancelled` for a running call stops it the same way
(`stopped_by: "cancelled"`; also ends `run_until_break` and a `batch`). Over stdio the server reads input while a tool runs, so a cancel is seen at once.

`batch` runs up to 50 calls (`calls: [{tool, arguments}]`) in one request, in order, and returns every result (images included) headed by
`[i] tool: ok|error`; it stops at the first error unless `stop_on_error` is false. Tools hidden by "Allow control" stay unreachable through it; it cannot be nested.

`screenshot` takes `crop {x, y, width, height}` (in frame pixels, applied first) and `scale` (0.25 - 4; shrinking averages, enlarging repeats pixels).

JSON results are also returned as `structuredContent`; every tool carries MCP annotations (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint: false`, `title`).

Numbers accept `255`, `"0xFF"` or `"$FF"`.

MCP resources (`resources/list`, `resources/read`): `mesen://guide` (how to drive the emulator), `mesen://status`, `mesen://buttons`,
`mesen://labels` (.mlb text). MCP prompts (`prompts/list`, `prompts/get`): `find_ram_value` (`what`), `playtest` (`goal`),
`analyze_routine` (`address`). Clients that show prompts let the user start these task descriptions with one click.

## Tests

```powershell
dotnet test Tests\Mcp\Mesen.Mcp.Tests.csproj                                              # protocol + argument unit tests
powershell -NoProfile -ExecutionPolicy Bypass -File Tests\Mcp\Run-IntegrationTests.ps1   # end-to-end, needs built Release
```

The integration script generates a tiny NES ROM (NMI handler increments `$00` every frame), then runs the same scenario
against `--mcp-http` (including token / Origin / method checks) and `--mcp` (stdio, also checks stdout is protocol-only).
**Rule:** every change under `UI/Mcp/` comes with the minimum tests that cover it (see `CLAUDE.md`).
Not covered automatically: the GUI-embedded server and the Preferences > MCP page, including the client selector and Copy button (checked manually; the snippet text itself is unit-tested), real clients other than Claude Code, `import_labels` for `.dbg`/`.sym`/`.cdb`/`.elf` (only `.fns` is generated by the tests; the importers are the debugger's own), and consoles other than the ones listed under limitations.

## Known limitations / TODO

- `disassemble` (default `mode=linear`) decodes from exactly the requested address, also for never-executed code; each line has `verified` (true = that code was executed). Unexecuted bytes may be data, and SNES decoding of unexecuted code uses the current M/X flags. `mode=listing` gives the debugger listing, which aligns to executed code and may show "unidentified".
- Breakpoints are kept by the MCP layer and are lost when a different ROM is loaded.
- Labels live in memory only; `export_labels`/`import_labels` use Mesen `.mlb` files. In headless mode `load_rom` drops the labels of the previous game (re-import them if needed). There is no separate call log; `get_callstack` and `get_profile` cover it.
- In headless mode the debugger is released after 5 minutes without tool calls (env `MESEN_MCP_DEBUGGER_IDLE_SEC`, `0` = never) unless breakpoints, a trace or kept Lua scripts exist; the next debug tool restarts it. Labels and breakpoints are restored, but CDL, profiler, access counters and event data are lost.
- Profiler, CDL and event data are only collected while the debugger is active, so call any debug tool (e.g. `get_cpu_state`) before running the frames you want to analyse.
- Breakpoints set through MCP are re-applied after `load_rom` (those for a CPU the new ROM does not have are ignored).
- NativeAOT publish (`PublishAot=true`, self-contained) builds with no warnings from `UI/Mcp` and passes the integration suite (needs a `settings.json` next to the exe, otherwise the first-run wizard opens instead of the MCP host).
- Tested on NES, Game Boy/GBC, SNES, PC Engine, SMS, WonderSwan and GBA (smoke tests; real ROMs from `roms\` are used when present). GBA needs `Firmware\gba_bios.bin` next to `Mesen.exe`, otherwise the game crashes right away.
