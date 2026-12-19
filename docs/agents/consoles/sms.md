# Sega Master System / Game Gear / SG-1000

CPU: Zilog Z80 = `Sms` (the same id for Game Gear and SG-1000). Resolution 256x192 (Game Gear shows 160x144). Lua CPU enum `emu.cpuType.sms`.

## CPU address map (`SmsMemory`, 64 KB) and ports (`SmsPort`, 256 ports)

| Range | What |
|---|---|
| `$0000-$03FF` | ROM page 0 start (always bank 0; contains interrupt vectors: RST `$00,$08,...,$38`, NMI `$66`) |
| `$0400-$3FFF`, `$4000-$7FFF`, `$8000-$BFFF` | ROM slots 0, 1, 2 (16 KB each) selected by the mapper |
| `$8000-$BFFF` | alternatively cartridge RAM when enabled by `$FFFC` bit 3/2 |
| `$C000-$DFFF` | Work RAM (8 KB); `$E000-$FFFF` mirrors it |
| `$FFFC-$FFFF` | Sega mapper registers (control, slot 0/1/2 bank numbers) - writes go to RAM *and* the mapper |

Z80 I/O ports (use `SmsPort` or `in`/`out`): `$3E` memory control, `$3F` I/O port control, `$7E` (read: V counter, write: PSG), `$7F` (read: H counter, write: PSG), `$BE` VDP data, `$BF` VDP control/status (read clears flags), `$DC`/`$C0` joypad 1 + part of 2, `$DD`/`$C1` joypad 2 + reset.

## Which memory type to use

`SmsWorkRam` (8 KB) for variable hunting, `SmsPrgRom` for scans, `SmsCartRam` (battery), `SmsVideoRam` (16 KB VRAM), `SmsPaletteRam` (32 bytes SMS / 64 bytes GG), `SmsPort`, `SmsMemory` (CPU view).

## Notes

- VDP registers are written via port `$BF` (two bytes: value, then `$80 + register number`); VRAM address is also set through `$BF` (low byte, then high byte | `$40` write / `$00` read).
- Frame interrupt: the VDP raises IRQ (`$0038`) at vblank; games `halt` or poll port `$BF`.
- Buttons for `set_input`: `up down left right a b` (button 1 = `a`, button 2 = `b`), `start` (Game Gear Start / SMS Pause); see `mesen://buttons` for the exact mapping.
- Registers: `PC, SP, A, F, B, C, D, E, H, L, AF, BC, DE, HL, I, R, IX, IY`.

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `Sms`. CPUs: `Sms`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `SmsMemory` | 65536 |
| `SmsPrgRom` | 262144 |
| `SmsWorkRam` | 8192 |
| `SmsCartRam` | 32768 |
| `SmsVideoRam` | 16384 |
| `SmsPaletteRam` | 32 |
| `SmsPort` | 256 |

### CPU registers (get_cpu_state)

- `Sms`: `PC`, `SP`, `A`, `D`, `F`, `B`, `C`, `E`, `H`, `L`, `AF`, `BC`, `DE`, `HL`, `I`, `R`, `IX`, `IY`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: fps (number), frameCount (number), masterClock (number), region (string)
- `fmAudio.*`: opll->slot_key_status (number), opll->test_flag (number), prevMasterClock (number)
- `fmAudio.opll->slot[11].*`: update_requests (number), volume (number)
- `fmAudio.opll->slot[12].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[13].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[14].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[15].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[16].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[17].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[1].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[2].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[3].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[4].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[5].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[6].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[7].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[8].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `fmAudio.opll->slot[9].*`: blk (number), blk_fnum (number), eg_out (number), eg_rate_h (number), eg_rate_l (number), eg_shift (number), eg_state (number), fnum (number), key_flag (number), number (number), output[0] (number), output[1] (number), pg_keep (number), pg_out (number), pg_phase (number), rks (number), sus_flag (number), tll (number), type (number), update_requests (number), volume (number)
- `memoryManager.*`: biosEnabled (boolean), cardEnabled (boolean), cartridgeEnabled (boolean), expEnabled (boolean), ggExtConfig (number), ggExtData (number), ggSendData (number), ggSerialConfig (number), ioEnabled (boolean), masterClock (number), openBus (number), workRamEnabled (boolean)
- `psg.*`: gameGearPanningReg (number), selectedReg (number)
- `psg.noise.*`: control (number), lfsr (number), lfsrInputBit (number), output (number), timer (number), volume (number)
- `psg.tone[0].*`: output (number), reloadValue (number), timer (number), volume (number)
- `psg.tone[1].*`: output (number), reloadValue (number), timer (number), volume (number)
- `psg.tone[2].*`: output (number), reloadValue (number), timer (number), volume (number)
- `vdp.*`: addressReg (number), backgroundColorIndex (number), bgPatternTableAddress (number), codeReg (number), colorTableAddress (number), controlPortMsbToggle (boolean), cycle (number), effectiveNametableAddress (number), enableDoubleSpriteSize (boolean), enableScanlineIrq (boolean), enableVerticalBlankIrq (boolean), frameCount (number), hcounterLatch (number), horizontalScroll (number), horizontalScrollLatch (number), horizontalScrollLock (boolean), internalPaletteRam0 (number), internalPaletteRam1 (number), internalPaletteRam10 (number), internalPaletteRam11 (number), internalPaletteRam12 (number), internalPaletteRam13 (number), internalPaletteRam14 (number), internalPaletteRam15 (number), internalPaletteRam16 (number), internalPaletteRam17 (number), internalPaletteRam18 (number), internalPaletteRam19 (number), internalPaletteRam2 (number), internalPaletteRam20 (number), internalPaletteRam21 (number), internalPaletteRam22 (number), internalPaletteRam23 (number), internalPaletteRam24 (number), internalPaletteRam25 (number), internalPaletteRam26 (number), internalPaletteRam27 (number), internalPaletteRam28 (number), internalPaletteRam29 (number), internalPaletteRam3 (number), internalPaletteRam30 (number), internalPaletteRam31 (number), internalPaletteRam4 (number), internalPaletteRam5 (number), internalPaletteRam6 (number), internalPaletteRam7 (number), internalPaletteRam8 (number), internalPaletteRam9 (number), m1_Use224LineMode (boolean), m2_AllowHeightChange (boolean), m3_Use240LineMode (boolean), maskFirstColumn (boolean), nametableAddress (number), nametableAddressMask (number), nametableHeight (number), paletteLatch (number), paletteRam0 (number), paletteRam1 (number), paletteRam10 (number), paletteRam11 (number), paletteRam12 (number), paletteRam13 (number), paletteRam14 (number), paletteRam15 (number), paletteRam16 (number), paletteRam17 (number), paletteRam18 (number), paletteRam19 (number), paletteRam2 (number), paletteRam20 (number), paletteRam21 (number), paletteRam22 (number), paletteRam23 (number), paletteRam24 (number), paletteRam25 (number), paletteRam26 (number), paletteRam27 (number), paletteRam28 (number), paletteRam29 (number), paletteRam3 (number), paletteRam30 (number), paletteRam31 (number), paletteRam32 (number), paletteRam33 (number), paletteRam34 (number), paletteRam35 (number), paletteRam36 (number), paletteRam37 (number), paletteRam38 (number), paletteRam39 (number), paletteRam4 (number), paletteRam40 (number), paletteRam41 (number), paletteRam42 (number), paletteRam43 (number), paletteRam44 (number), paletteRam45 (number), paletteRam46 (number), paletteRam47 (number), paletteRam48 (number), paletteRam49 (number), paletteRam5 (number), paletteRam50 (number), paletteRam51 (number), paletteRam52 (number), paletteRam53 (number), paletteRam54 (number), paletteRam55 (number), paletteRam56 (number), paletteRam57 (number), paletteRam58 (number), paletteRam59 (number), paletteRam6 (number), paletteRam60 (number), paletteRam61 (number), paletteRam62 (number), paletteRam63 (number), paletteRam7 (number), paletteRam8 (number), paletteRam9 (number), renderingEnabled (boolean), scanline (number), scanlineCounter (number), scanlineCounterLatch (number), scanlineIrqPending (boolean), sg16KVramMode (boolean), shiftSpritesLeft (boolean), spriteCollision (boolean), spriteOverflow (boolean), spriteOverflowIndex (number), spritePatternSelector (number), spriteTableAddress (number), syncDisabled (boolean), textColorIndex (number), useLargeSprites (boolean), useMode4 (boolean), vcounter (number), verticalBlankIrqPending (boolean), verticalScroll (number), verticalScrollLatch (number), verticalScrollLock (boolean), visibleScanlineCount (number), vramBuffer (number)

<!-- END GENERATED -->
