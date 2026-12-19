# Lua scripting guide

MesenCE embeds **Lua 5.5**. Scripts use the global `emu` table; the complete list of functions and enums is in
[reference/lua-api.md](reference/lua-api.md). This page explains how scripts behave - read it before writing one.

Two ways to run a script:

- MCP: `run_lua {code, name?, keep?}`. The top-level code runs immediately and the reply contains the log (`emu.log` output and errors).
  With `keep=false` (default) the script is unloaded as soon as the top-level code returns, so **callbacks you register are removed too**.
  With `keep=true` the script stays loaded: callbacks fire while frames run (`run_frames`, `set_input`, `run_until`, `resume`);
  read new output with `get_script_log {script_id}` and unload with `remove_script {script_id}`.
- GUI: the debugger's Script window (F5 runs, `emu.` autocompletes).

Running Lua (like disassembly) starts the debugger, so emulation becomes slower. Do the cheap checks with the plain MCP tools and use Lua when you need per-frame or per-access logic.

## What is and is not available

- Libraries: base, `string`, `table`, `math`, `utf8`, `coroutine`, `debug`. **`io`, `os`, `package`/`require` and `socket` are `nil`** (they are disabled unless the user turns on the debugger option "allow access to I/O and OS functions"; do not rely on them).
- A script may run for at most **1 second** per execution (top-level code, and each callback). An endless loop is aborted with `Maximum execution time (1 seconds) exceeded.` Keep callbacks short.
- Errors are reported in the log as `name:line: message` (for example `mcp:1: attempt to index a nil value`); the log then lacks `Script loaded successfully.`. `run_lua` itself still succeeds, so **read the log**.
- `emu.getScriptDataFolder()` returns the folder where a script may keep data files; it is only meaningful when I/O access is enabled.

## The execution model

Lua runs on the emulation thread. A script is event driven:

1. The top-level code runs once: register callbacks, draw, read state.
2. The emulator calls your callbacks while it runs. Nothing runs between frames unless you registered a callback.

```lua
-- test:nes
-- A frame counter that logs once; callbacks are registered, then removed when run_lua unloads the script.
local frames = 0
local ref = emu.addEventCallback(function() frames = frames + 1 end, emu.eventType.endFrame)
emu.log("registered callback " .. tostring(ref))
emu.removeEventCallback(ref, emu.eventType.endFrame)
```

### Event callbacks (`emu.addEventCallback(fn, emu.eventType.X)`)

| Event | When |
|---|---|
| `startFrame` / `endFrame` | frame start / end (end = vblank starts). `endFrame` is the normal place for per-frame logic and drawing |
| `nmi`, `irq` | the CPU takes an NMI / IRQ (not on every console) |
| `reset` | console reset |
| `inputPolled` | after the input devices were updated (once per frame) - the right place for `emu.setInput` |
| `codeBreak` | execution broke (breakpoint, step) |
| `stateLoaded`, `stateSaved` | a save state was loaded / saved |
| `scriptEnded` | the script is being stopped (clean-up) |

`addEventCallback` returns a reference; pass it to `removeEventCallback(ref, eventType)`.

### Memory callbacks (`emu.addMemoryCallback(fn, callbackType, startAddress, endAddress?, cpuType?, memType?)`)

`callbackType` is `read`, `write` or `exec`. The function receives `(address, value)`.

- For reads the callback runs **after** the read; for writes **before** the write; for `exec` when the instruction starts.
- If the function **returns an integer**, it replaces the value read/written (you can freeze or alter values).
- The range is in the CPU address space of `cpuType` unless you pass `memType` (for example `emu.memType.nesInternalRam` to use raw RAM offsets).
- Callbacks run for every access in the range - narrow ranges keep the emulator fast. Avoid `exec` over large ranges.

```lua
-- test:nes
-- Log (at most 5 times) every write to $0000..$0007, and force RAM[0] to stay below 100.
local logged = 0
local ref = emu.addMemoryCallback(function(address, value)
  if logged < 5 then
    logged = logged + 1
    emu.log(string.format("write %04X <- %02X", address, value))
  end
  if address == 0 and value >= 100 then return 0 end   -- replaces the value being written
end, emu.callbackType.write, 0x0000, 0x0007)
emu.removeMemoryCallback(ref, emu.callbackType.write, 0x0000, 0x0007)
emu.log("ok")
```

## Reading and writing memory

`emu.read(address, memType, signed?)`, `emu.read16`, `emu.read32`, `emu.write(address, value, memType)`, `write16`, `write32`.

- **`memType` is required** and decides the address space. `emu.memType.nesMemory` is the CPU bus (reads of I/O registers can have side effects); `emu.memType.nesDebug` is the same bus with **no side effects** - use it from scripts that only look. The raw regions (`nesInternalRam`, `snesWorkRam`, `gbHighRam`, `nesPrgRom`...) take offsets inside the region. Names per console are in the console pages; the full list is in the `emu.memType` table of the reference.
- 16/32-bit reads are little-endian.
- `emu.getMemorySize(memType)` gives a region's size; `emu.convertAddress(address, memType?, cpuType?)` converts between CPU addresses and ROM/RAM offsets (returns `{address, memType}`).
- `emu.getLabelAddress("label")` resolves a label to `{address, memType}`.

```lua
-- test:nes
local ram0 = emu.read(0x0000, emu.memType.nesInternalRam)
local reset = emu.read16(0xFFFC, emu.memType.nesDebug)
local pc = emu.convertAddress(0xC000, emu.memType.nesMemory)
emu.log(string.format("RAM[0]=%d reset=%04X prgOffset=%X size=%d", ram0, reset, pc.address, emu.getMemorySize(emu.memType.nesInternalRam)))
```

## State and registers

- `emu.getState()` returns one flat table with dotted keys: `emu.getState()["ppu.scanline"]`, `["cpu.pc"]`, `["frameCount"]`, `["masterClock"]`. The keys differ per console - they are listed in the "emu.getState() keys" section of each console page.
- `emu.setState(table)` writes values back (only the keys you give). `emu.getCpuState(cpuType?)` / `emu.setCpuState(table, cpuType?)` return/modify just the CPU registers (the same keys as the `cpu.*` entries of `getState`, without the prefix; names may change between versions).
- `emu.getRomInfo()` -> `{name, path, fileSha1Hash, ...}`; `emu.getCpuCycleCount()`, `emu.getMasterClock()`.

```lua
-- test:nes
local s = emu.getState()
emu.log("frame " .. s.frameCount .. " scanline " .. s["ppu.scanline"] .. " pc " .. string.format("%04X", emu.getCpuState().pc))
```

## Input

`emu.getInput(port)` returns a table of buttons (`a b select start up down left right` on the NES; the keys depend on the controller). `emu.setInput(table, port)` overrides the named buttons (others stay under user control) until the next `inputPolled`. Call it from an `inputPolled` callback so the game sees it in the same frame.
`emu.isKeyPressed("A")`, `emu.getPressedKeys()` and `emu.getMouseState()` read the host keyboard/mouse (not useful for headless agents).

```lua
-- test:nes
-- Hold Start for the duration the script stays loaded (use run_lua keep=true).
local ref = emu.addEventCallback(function() emu.setInput({ start = true }, 0) end, emu.eventType.inputPolled)
emu.removeEventCallback(ref, emu.eventType.inputPolled)
emu.log("input hook installed and removed")
```

## Drawing and the screen

- Draw calls (`drawPixel`, `drawLine`, `drawRectangle`, `drawString`, `drawSurface`, `clearScreen`) draw **overlays** that last `duration` frames (default 1) - repeat them from an `endFrame` callback. Colors are `0xAARRGGBB` with an **inverted alpha**: `0x00` = fully opaque, `0xFF` = fully transparent. So `0xFFFFFF` is opaque white, `0xFF000000` is invisible (used as "no background"), `0x30FF4040` is a mostly opaque red.
- `emu.selectDrawSurface(emu.drawSurface.consoleScreen | scriptHud, scale?)`: `consoleScreen` draws into the emulated picture (visible in `screenshot`, recordings); `scriptHud` is a separate layer that does not appear in screenshots/videos.
- `emu.getScreenSize()` -> `{width, height}`; `emu.getScreenBuffer()` returns ARGB pixels (a Lua array, row by row) that you can modify and write back with `emu.setScreenBuffer`; `emu.getPixel(x, y)` reads one; `emu.takeScreenshot()` returns a PNG file as a binary string (use the `screenshot` MCP tool when you just want to look).
- Text: `emu.drawString(x, y, text, textColor?, backgroundColor?, maxWidth?, duration?, delay?)`; `emu.measureString(text)` gives the size.

```lua
-- test:nes
emu.selectDrawSurface(emu.drawSurface.consoleScreen)
emu.drawRectangle(8, 8, 96, 16, 0x302060FF, true, 1)
emu.drawString(10, 12, "frame " .. emu.getState().frameCount, 0xFFFFFF, 0xFF000000, 0, 1)
emu.log("size " .. emu.getScreenSize().width .. "x" .. emu.getScreenSize().height)
```

## Controlling emulation from Lua

`emu.breakExecution()` pauses, `emu.resume()` continues, `emu.step(count, emu.stepType.step|stepOver|stepOut|ppuFrame|..., cpuType?)` steps, `emu.reset()`, `emu.rewind(seconds)` (exec callback only), `emu.stop(exitCode)` ends the process in `--testRunner` mode. With MCP prefer the dedicated tools (`run_frames`, `step`, `pause`) - they return richer results.

Save states: `emu.createSavestate()` returns a binary string and `emu.loadSavestate(string)` restores it - **both, and `emu.rewind`, may only be called from inside an `exec` memory callback of the main CPU** (otherwise the script errors). From MCP use `save_state` / `load_state` slots instead.

## Analysis helpers

- `emu.getAccessCounters(emu.counterType.writeCount, memType)` returns per-byte counters (read/write/exec counts and last-access clocks) - the Lua twin of `get_access_counts`; `emu.resetAccessCounters()`.
- `emu.getCdlData(...)` returns the code/data log flags; `emu.addCheat(type, code)` / `emu.clearCheats()` manage cheats.
- `emu.log(x)` accepts strings, numbers and tables. `emu.displayMessage(category, text)` shows an on-screen message (GUI only).

## Patterns that work

| Goal | Pattern |
|---|---|
| Log every time a value changes | `addMemoryCallback` on `write` for the address, compare with the last value, `emu.log` |
| Per-frame HUD / overlay | `addEventCallback(fn, emu.eventType.endFrame)` + `drawString` |
| Freeze a variable (infinite lives) | `addMemoryCallback(function() return 3 end, emu.callbackType.read, addr)` - or `write` returning the value; or `set_cheats` for supported cheat codes |
| Find the code that writes RAM | `write` callback logging the program counter (`emu.getCpuState().pc`) and the value; narrow the range first |
| Wait N frames inside Lua | count `endFrame` callbacks; do not busy-loop (1 second limit) |
| Dump a table | `emu.log(tbl)` or iterate with `pairs` and `string.format` |

## Common mistakes

- Using `run_lua` with `keep=false` and expecting callbacks to keep firing. Use `keep=true`.
- Forgetting `memType`: `emu.read(0x10)` fails; always pass the memory type.
- Reading hardware registers through `nesMemory` in a script and disturbing the game (clearing vblank flags): use the `*Debug` types.
- Heavy work in `exec` callbacks across wide ranges (very slow) or loops longer than 1 s (aborted).
- Treating colors as plain RGB: the top byte is an *inverted* alpha (`0x00` opaque), so `0xFF000000 | rgb` is invisible.
