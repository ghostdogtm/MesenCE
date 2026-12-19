# Game Boy / Game Boy Color

CPU: Sharp LR35902 (Z80-like) = `Gameboy`, 160x144 pixels. MCP console id `Gameboy` (GB and GBC). Lua CPU enum `emu.cpuType.gameboy`.

## CPU address map (`GameboyMemory`, 64 KB)

| Range | What |
|---|---|
| `$0000-$00FF` | Boot ROM while enabled (then cartridge) |
| `$0000-$7FFF` | Cartridge ROM: `$0000-$3FFF` bank 0, `$4000-$7FFF` switchable bank (mapper registers are written to this range) |
| `$8000-$9FFF` | Video RAM (two banks on GBC, bank register `$FF4F`) |
| `$A000-$BFFF` | Cartridge RAM (battery save) |
| `$C000-$DFFF` | Work RAM (8 KB; GBC: `$D000-$DFFF` switchable via `$FF70`); `$E000-$FDFF` is an echo of it |
| `$FE00-$FE9F` | OAM sprite table (40 sprites x 4 bytes: Y+16, X+8, tile, flags) |
| `$FF00-$FF7F` | I/O registers |
| `$FF80-$FFFE` | High RAM (127 bytes, fast, often used for variables and the OAM DMA routine) |
| `$FFFF` | Interrupt enable (IE) |

## Which memory type to use

`GbWorkRam` (8 KB) and `GbHighRam` (127 B) for variable hunting; `GbPrgRom` for ROM scans; `GbCartRam` for saves; `GbVideoRam`, `GbSpriteRam`, `GbBootRom`, plus `GbBgPaletteRam`/`GbObjPaletteRam` on GBC. `GameboyMemory` is the CPU view. Lua enum: `emu.memType.gameboyMemory`, `gbWorkRam`, `gbHighRam`...

## Important registers

| Address | Name | Notes |
|---|---|---|
| `$FF00` | JOYP | Select buttons/d-pad (bits 5/4), read bits 3-0 (0 = pressed) |
| `$FF0F` / `$FFFF` | IF / IE | Interrupts: bit 0 VBlank, 1 LCD STAT, 2 Timer, 3 Serial, 4 Joypad. Vectors `$0040,$0048,$0050,$0058,$0060` |
| `$FF40` | LCDC | bit 7 LCD on, bit 4 tile data area, bit 3 BG map, bit 1 sprites on, bit 0 BG on |
| `$FF41`, `$FF44`, `$FF45` | STAT, LY, LYC | `LY` is the current scanline (144-153 = VBlank) |
| `$FF42/$FF43`, `$FF4A/$FF4B` | SCY/SCX, WY/WX | Scroll and window position |
| `$FF46` | OAM DMA | Writing `xx` copies `$xx00-$xx9F` to OAM |
| `$FF47-$FF49` | BGP, OBP0, OBP1 | Monochrome palettes |
| `$FF04-$FF07` | DIV, TIMA, TMA, TAC | Timer |

Buttons for `set_input`: `a b select start up down left right`.

## Notes

- Game logic usually runs from the VBlank interrupt (`$0040`) or a halt loop; `halt` (`$76`) waits for an interrupt.
- ROM banking: a CPU address in `$4000-$7FFF` maps to different ROM bytes depending on the mapper; use `GbPrgRom` offsets (`bank * $4000 + (address - $4000)`) for scans.

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `Gameboy`. CPUs: `Gameboy`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `GameboyMemory` | 65536 |
| `GbPrgRom` | 32768 |
| `GbWorkRam` | 8192 |
| `GbHighRam` | 127 |
| `GbBootRom` | 256 |
| `GbVideoRam` | 8192 |
| `GbSpriteRam` | 160 |

### CPU registers (get_cpu_state)

- `Gameboy`: `PC`, `SP`, `A`, `D`, `F`, `B`, `C`, `E`, `H`, `L`, `AF`, `BC`, `DE`, `HL`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: clockRate (number), consoleType (string), fps (number), frameCount (number), hasBattery (boolean), masterClock (number), region (string)
- `apu.*`: apuEnabled (boolean), clockCounter (number), enableLeftNoise (number), enableLeftSq1 (number), enableLeftSq2 (number), enableLeftWave (number), enableRightNoise (number), enableRightSq1 (number), enableRightSq2 (number), enableRightWave (number), extAudioLeftEnabled (boolean), extAudioRightEnabled (boolean), frameSequenceStep (number), leftVolume (number), overclockApuEnabled (boolean), powerOnCycle (number), prevClockCount (number), prevLeftOutput (number), prevRightOutput (number), rightVolume (number), skipFirstEventCounter (number)
- `apu.noise.*`: divisor (number), enabled (boolean), envPeriod (number), envRaiseVolume (boolean), envStopped (boolean), envTimer (number), envVolume (number), length (number), lengthEnabled (boolean), output (number), periodShift (number), shiftRegister (number), shortWidthMode (boolean), timer (number), volume (number)
- `apu.noise.dac.*`: counter (number), volume (number)
- `apu.square1.*`: duty (number), dutyPos (number), enabled (boolean), envPeriod (number), envRaiseVolume (boolean), envStopped (boolean), envTimer (number), envVolume (number), firstStep (boolean), frequency (number), length (number), lengthEnabled (boolean), output (number), sweepEnabled (boolean), sweepFreq (number), sweepNegate (boolean), sweepNegateCalcDone (boolean), sweepPeriod (number), sweepShift (number), sweepTimer (number), sweepUpdateDelay (number), timer (number), volume (number)
- `apu.square1.dac.*`: counter (number), volume (number)
- `apu.square2.*`: duty (number), dutyPos (number), enabled (boolean), envPeriod (number), envRaiseVolume (boolean), envStopped (boolean), envTimer (number), envVolume (number), firstStep (boolean), frequency (number), length (number), lengthEnabled (boolean), output (number), sweepEnabled (boolean), sweepFreq (number), sweepNegate (boolean), sweepNegateCalcDone (boolean), sweepPeriod (number), sweepShift (number), sweepTimer (number), sweepUpdateDelay (number), timer (number), volume (number)
- `apu.square2.dac.*`: counter (number), volume (number)
- `apu.wave.*`: allowRamAccess (boolean), dacEnabled (boolean), enabled (boolean), frequency (number), length (number), lengthEnabled (boolean), output (number), position (number), ram0 (number), ram1 (number), ram10 (number), ram11 (number), ram12 (number), ram13 (number), ram14 (number), ram15 (number), ram2 (number), ram3 (number), ram4 (number), ram5 (number), ram6 (number), ram7 (number), ram8 (number), ram9 (number), sampleBuffer (number), timer (number), volume (number)
- `apu.wave.dac.*`: counter (number), volume (number)
- `controlManager.*`: inputSelect (number), pollCounter (number)
- `controlManager.controlDevices[0].*`: strobe (boolean)
- `controlManager.controlDevices[1].*`: strobe (boolean)
- `cpu.*`: a (number), b (number), c (number), cycleCount (number), d (number), e (number), eiPending (boolean), flags (number), h (number), haltBug (boolean), haltCounter (number), ime (boolean), l (number), pc (number), prevIrqVector (number), sp (number), stopped (boolean)
- `dmaController.*`: cgbDmaDest (number), cgbDmaLength (number), cgbDmaSource (number), cgbHdmaPending (boolean), cgbHdmaRunning (boolean), cgbHdmaTrigger (boolean), dmaCounter (number), dmaReadBuffer (number), dmaStartDelay (number), internalDest (number), oamDmaRunning (boolean), oamDmaSource (number)
- `memoryManager.*`: apuCycleCount (number), cgbHighSpeed (boolean), cgbRegFF72 (number), cgbRegFF73 (number), cgbRegFF74 (number), cgbRegFF75 (number), cgbRegRpInfrared (number), cgbSwitchSpeedRequest (boolean), cgbWorkRamBank (number), disableBootRom (boolean), irqEnabled (number), irqRequests (number), mostRecentSerialBit (boolean), serialBitCount (number), serialControl (number), serialData (number)
- `ppu.*`: bgEnabled (boolean), bgPalette (number), bgTileSelect (boolean), bgTilemapSelect (boolean), cgbBgPalAutoInc (boolean), cgbBgPalPosition (number), cgbEnabled (boolean), cgbObjPalAutoInc (boolean), cgbObjPalPosition (number), cgbVramBank (number), control (number), cycle (number), frameCount (number), largeSprites (boolean), lcdEnabled (boolean), ly (number), lyCoincidenceFlag (boolean), lyCompare (number), objPalette0 (number), objPalette1 (number), scanline (number), scrollX (number), scrollY (number), spritesEnabled (boolean), statIrqFlag (boolean), status (number), windowEnabled (boolean), windowTilemapSelect (boolean), windowX (number), windowY (number)
- `timer.*`: control (number), counter (number), divider (number), modulo (number), needReload (boolean), reloaded (boolean), timerDivider (number), timerEnabled (boolean)

<!-- END GENERATED -->
