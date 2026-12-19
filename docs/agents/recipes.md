# Recipes: step-by-step workflows

Each recipe lists real tool calls (arguments in JSON shorthand). Tools return JSON text; status replies of run/input tools include
the `set_watch` values, so you rarely need an extra read. Memory type names used below are NES ones; see `consoles/<id>.md` for yours.

## 1. Get a game running

1. `load_rom {"path": "C:\\roms\\game.nes"}` -> console, CPUs, `format`.
2. `screenshot {"scale": 0.5}` (or `get_screen_text`) to see where you are.
3. `set_input {"sequence": [{"buttons": ["start"], "frames": 3}, {"frames": 60}, {"buttons": ["start"], "frames": 3}]}` - presses Start, waits 60 frames, presses again. A step without buttons just waits.
4. `run_frames {"frames": 120, "capture_every": 30, "scale": 0.4}` returns one image grid of 5 screenshots: see motion without 5 calls.

## 2. Find where a game keeps a value (lives, health, score, timer...)

Cheat-finder style search on the work RAM:

1. `memory_search_start {"type": "NesInternalRam"}` (`size: 2` for 16-bit values; SNES: `SnesWorkRam`; GB: `GbWorkRam` then `GbHighRam`).
2. Change the value in the game (lose a life: play with `set_input`/`run_frames`).
3. `memory_search_filter {"op": "decreased", "by": 1}` - or `eq` with the number you read on screen, `changed`, `unchanged`, `increased`.
4. Repeat 2-3 until few candidates remain (`memory_search_results {"limit": 20}`).
5. Confirm: `write_memory {"type": "NesInternalRam", "address": "0x75", "hex": "09"}` and check the screen; then name it: `set_label {"name": "lives", "address": "0x75", "memory_type": "NesInternalRam"}` and watch it: `set_watch {"entries": [{"name": "lives", "type": "NesInternalRam", "address": "0x75"}], "append": true}`.

Alternative when you cannot say how the value changes: `memory_snapshot {"name": "a", "type": "NesInternalRam"}`, do the action, `memory_diff {"name": "a"}` -> changed byte ranges with old/new values. Do an "idle" snapshot pair first (diff of two idle moments) to learn which bytes change by themselves (timers, RNG) and ignore them.

## 3. Find the code that touches a variable

1. Debugger tools start on demand. `set_breakpoint {"address": "0x75", "type": "w"}` (write to `$0075`; add `"condition": "value == 0"` to stop only for certain values).
2. Cause the change in game, then `run_until_break {"timeout_ms": 20000}`. Reply includes PC and registers.
3. `get_callstack` for the callers, `disassemble {"address": "<pc - 16>", "rows": 24}` for the code around it, `step` for single steps.
4. Name what you found: `set_label {"name": "decrement_lives", "address": "<pc>"}`; `remove_breakpoint {"id": 1}` when done.

Cheaper first look without stopping: `reset_access_counts`, play, `get_access_counts {"type": "NesInternalRam", "kind": "write", "limit": 30}` lists the most written addresses.

## 4. Understand a routine

1. `disassemble {"address": "$C020", "rows": 40}` (works on never-executed code too: `verified:false` lines are best-effort).
2. `trace_start {"condition": "PC >= $C000 && PC < $C100"}`, run a few frames, `get_trace {"rows": 200}` shows what really executed with registers; `trace_stop`.
3. Explore callees with more `disassemble` calls; mark regions with labels (`set_label`) and comments; export them for later: `export_labels {"path": "C:\\work\\game.mlb"}` and `import_labels` next session.
4. Use `get_profile` after some frames to see which functions burn the most cycles, `get_cdl_stats` / `save_cdl` to see how much code vs data was seen.
5. `get_events` shows PPU/APU/mapper register accesses of the current frame with scanline and cycle - the event viewer in text form.

## 5. Find text, tables and code patterns in ROM

- ASCII-like text: `search_bytes {"type": "NesPrgRom", "text": "GAME OVER"}`.
- Custom text encodings: supply a Thingy `.tbl` file: `search_bytes {"type": "NesPrgRom", "text": "GAME OVER", "tbl_path": "C:\\work\\game.tbl"}`; read on-screen text with `get_screen_text {"tbl_path": "..."}` (tile numbers are translated to characters).
- Byte patterns with wildcards: `search_bytes {"type": "NesPrgRom", "pattern": "A9 ?? 8D 00 20"}` (LDA #imm / STA $2000 = PPUCTRL writes). Results carry the offset and surrounding bytes; use `convertAddress` in Lua or labels to map a ROM offset to a CPU address.
- Large searches over registers/CPU spaces start the debugger; prefer the raw memory type (`NesPrgRom`) or `start`/`length`.

## 6. Play towards a goal

1. `set_watch` for position/lives/score so every reply shows them.
2. Move in chunks: `set_input {"sequence": [{"buttons": ["right"], "frames": 30}, {"buttons": ["right", "a"], "frames": 20}]}`.
3. Wait for events instead of guessing frame counts: `run_until {"conditions": [{"type": "NesInternalRam", "address": "0x75", "op": "decreased"}], "max_frames": 600, "buttons": ["right"]}` holds Right until the lives byte decreases (or 600 frames pass). Conditions: `eq ne lt gt le ge changed unchanged increased decreased`; `mode: "all"` needs every condition; `screen_changed: true` waits for a screen transition.
4. `save_state {"slot": "before_boss"}` before risky parts; `load_state {"slot": "before_boss"}` to retry. Try variants and compare results by reading the watch values.
5. Verify visually with `screenshot {"crop": {"x": 0, "y": 0, "width": 128, "height": 64}, "scale": 2}`; use `get_screen_hash` to detect "did anything change" for a few tokens.

Batch several steps in one request: `batch {"calls": [{"tool": "set_input", "arguments": {"buttons": ["a"], "frames": 2}}, {"tool": "run_frames", "arguments": {"frames": 10}}, {"tool": "read_memory", "arguments": {"type": "NesInternalRam", "address": "0x75"}}]}`.

## 7. Cheats and patches

- Temporary: `write_memory` to RAM (resets on reload) or `set_cheats {"codes": ["NesGameGenie:SXIOPO"]}` (Game Genie / Pro Action Replay / GameShark formats per console; `get_cheats` lists them). Cheats are not saved to disk.
- Permanent ROM change: `write_memory {"type": "NesPrgRom", "address": "0x1234", "hex": "EA EA"}` then `save_rom {"path": "C:\\work\\patched.nes"}` or `save_rom {"path": "C:\\work\\fix.ips", "ips": true}` for a patch file.

## 8. Record evidence: movies, video, audio

- Input movie (reproducible run): `movie_record {"path": "C:\\work\\run.mmo", "from": "power_on"}`, play with `set_input` / `run_frames`, `movie_stop`. Replay with `movie_play {"path": ...}` + `run_frames`; `get_movie_state` tells the progress.
- `record_video_start {"path": "C:\\work\\clip.gif", "codec": "gif"}` ... `record_video_stop`; `record_audio_start {"path": "C:\\work\\audio.wav"}` ... `record_audio_stop`.
- Save states: `save_state {"path": "C:\\work\\stage3.mss"}` for files that survive the session (slots are in memory only). States are tied to the emulator core version.

## 9. Drive everything from Lua when logic must run every frame

Use `run_lua` with `keep=true` for per-frame or per-access logic; see [lua-guide.md](lua-guide.md). Example: log every change of a variable together with the program counter.

```lua
-- test:nes
-- Log changes of RAM[0] (frame counter in the test ROM) together with the PC of the writing instruction.
local last = -1
local ref = emu.addMemoryCallback(function(address, value)
  if value ~= last then
    last = value
    emu.log(string.format("[%d] RAM[0] <- %d at PC=%04X", emu.getState().frameCount, value, emu.getCpuState().pc))
  end
end, emu.callbackType.write, 0x0000)
emu.removeMemoryCallback(ref, emu.callbackType.write, 0x0000)
emu.log("ok")
```

Run it for real: `run_lua {"code": "...", "keep": true}` (callback stays), `run_frames {"frames": 60}`, `get_script_log {"script_id": N}`, `remove_script {"script_id": N}`.

## 10. Look at graphics data

`get_palette`, `get_tilemap {"layer": 0}` (whole background map as PNG), `get_sprites {"image": true}` (sprite list + sprite layer image), `get_screen_text` (tile numbers on the visible layer). Raw tile data lives in the video memory types (`NesPpuMemory` `$0000-$1FFF`, `SnesVideoRam`, `GbVideoRam`...): read it with `read_memory` and decode as planar tiles (NES 2bpp: 16 bytes per 8x8 tile, low plane first).

## 11. Test other consoles

`load_rom` any supported ROM; the same tools work. Differences are in memory type names, registers and buttons: read `consoles/<id>.md`, `list_memory_types`, `mesen://buttons`. A Game Boy ROM: work RAM is `GbWorkRam` + `GbHighRam`; SNES: `SnesWorkRam` (128 KB), CPU space `SnesMemory` uses 24-bit addresses.

## 12. When something fails

| Symptom | Likely cause / fix |
|---|---|
| "No ROM loaded" | call `load_rom` first |
| `stopped_by: "timeout"` | the call hit `max_ms` (default 50 s); call again or lower the frame count |
| Tool is slow / emulation slow | the debugger was started (Lua, disassembly, breakpoints...); remove scripts/breakpoints (`remove_script`, `remove_breakpoint`) or use RAM-only tools |
| Search finds nothing | wrong memory type or value size/signedness; start with 1 byte and `changed`/`unchanged`; some games store values as BCD or scaled by 8/16 |
| Lua script has no effect | `run_lua` without `keep=true` unloads callbacks; read the log for errors (`name:line:`) |
| Address in expression gives the wrong byte | banked ROM or mirrors: use the raw memory type, or `:addr` for absolute addresses |
| Picture unchanged after input | buttons only count while frames run; `set_input` has `frames` (default 1) - give the game time to react |
