# NES / Famicom

CPU: Ricoh 2A03 (6502 without decimal mode). MCP console id `Nes`, CPU `Nes`. Resolution 256x240 (visible 256x224 on NTSC). Lua CPU enum `emu.cpuType.nes`.

## CPU address map (`NesMemory`, 64 KB)

| Range | What |
|---|---|
| `$0000-$07FF` | Internal RAM (2 KB), mirrored up to `$1FFF`. Zero page `$00-$FF`, stack `$0100-$01FF`, usually OAM shadow at `$0200-$02FF` |
| `$2000-$2007` | PPU registers (mirrored every 8 bytes up to `$3FFF`) |
| `$4000-$4013`, `$4015`, `$4017` | APU registers |
| `$4014` | OAM DMA (write page number: copies `$xx00-$xxFF` to sprite RAM) |
| `$4016`, `$4017` | Controller ports (strobe on `$4016`; reads give one button per read, bit 0) |
| `$4020-$5FFF` | Mapper registers / expansion |
| `$6000-$7FFF` | Cartridge work RAM (battery saves), if present |
| `$8000-$FFFF` | PRG ROM, banked by the mapper. Vectors: NMI `$FFFA`, RESET `$FFFC`, IRQ/BRK `$FFFE` (little endian) |

## Which memory type to use

- `NesInternalRam` - the 2 KB of RAM: use this for **memory search, snapshots and variable hunting** (does not start the debugger).
- `NesMemory` - what the CPU sees (mirrors, registers, banked ROM). Reads of PPU/APU registers have side effects; use `NesDebug` in Lua (`emu.memType.nesDebug`) or `evaluate`/`read_memory` through the debugger for side-effect-free reads.
- `NesPrgRom` - the whole PRG ROM, unbanked (file offset without the 16-byte iNES header). Use it for `search_bytes`, text and table hunting. `NesWorkRam` - cartridge RAM (`$6000` area).
- `NesPpuMemory` (16 KB PPU bus): `$0000-$1FFF` pattern tables (CHR), `$2000-$2FFF` nametables, `$3F00-$3F1F` palettes. `NesChrRam`/`NesChrRom`, `NesNametableRam`, `NesPaletteRam`, `NesSpriteRam` (OAM, 256 bytes, 64 sprites x 4: Y, tile, attributes, X), `NesSecondarySpriteRam` give direct access to the pieces.

## Registers worth knowing

| Address | Name | Notes |
|---|---|---|
| `$2000` PPUCTRL | bit 7 NMI enable, bit 5 8x16 sprites, bit 4 BG pattern table, bit 3 sprite pattern table, bit 2 VRAM increment, bits 1-0 nametable |
| `$2001` PPUMASK | bits 3/4 show BG/sprites, bits 1/2 show leftmost 8 pixels, bits 5-7 emphasis |
| `$2002` PPUSTATUS | bit 7 vblank, bit 6 sprite-0 hit, bit 5 sprite overflow (reading clears vblank and resets the write latch) |
| `$2003/$2004` OAMADDR/OAMDATA | `$2005` PPUSCROLL (X then Y), `$2006` PPUADDR (high then low), `$2007` PPUDATA |
| `$4016/$4017` | Joypads: bit 0 of each read; order A, B, Select, Start, Up, Down, Left, Right |

Controller buttons for `set_input`: `a b select start up down left right`.

## Notes

- Most games run game logic in the NMI handler (once per frame) or in the main loop with a vblank wait; breakpoints with condition `scanline == 241` or an `nmi` event stop at vblank.
- Hunting a variable: `NesInternalRam` addresses are CPU addresses `$0000-$07FF`. In expressions `[$0075]` reads that byte.
- Mapper-specific bank switching means the same CPU address can show different ROM; use `:addr` (absolute address) in expressions or `convertAddress` in Lua to get the file offset.
- Famicom Disk System, VS System, NSF and Game Boy mode (`NesGameBoyMode.lua`) exist; check `get_status` `console`/`format`.

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `Nes`. CPUs: `Nes`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `NesMemory` | 65536 |
| `NesPpuMemory` | 16384 |
| `NesPrgRom` | 16384 |
| `NesInternalRam` | 2048 |
| `NesWorkRam` | 8192 |
| `NesNametableRam` | 2048 |
| `NesSpriteRam` | 256 |
| `NesSecondarySpriteRam` | 32 |
| `NesPaletteRam` | 32 |
| `NesChrRam` | 8192 |

### CPU registers (get_cpu_state)

- `Nes`: `PC`, `SP`, `A`, `X`, `Y`, `PS`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: clockRate (number), consoleType (string), fps (number), frameCount (number), masterClock (number), region (string)
- `apu.dmc.*`: bitsRemaining (number), bufferEmpty (boolean), bytesRemaining (number), currentAddr (number), disableDelay (number), irqEnabled (boolean), loopFlag (boolean), needToRun (boolean), outputLevel (number), readBuffer (number), sampleAddr (number), sampleLength (number), shiftRegister (number), silenceFlag (boolean), transferStartDelay (number)
- `apu.dmc.timer.*`: lastOutput (number), period (number), timer (number)
- `apu.frameCounter.*`: blockFrameCounterTick (number), currentStep (number), inhibitIRQ (boolean), irqFlag (boolean), irqFlagClearClock (number), newValue (number), previousCycle (number), stepMode (number), writeDelayCounter (number)
- `apu.noise.*`: modeFlag (boolean), shiftRegister (number)
- `apu.noise.envelope.*`: constantVolume (boolean), counter (number), divider (number), start (boolean), volume (number)
- `apu.noise.envelope.lengthCounter.*`: counter (number), enabled (boolean), halt (boolean), newHaltValue (boolean), previousValue (number), reloadValue (number)
- `apu.noise.timer.*`: lastOutput (number), period (number), timer (number)
- `apu.square1.*`: duty (number), dutyPos (number), realPeriod (number), reloadSweep (boolean), sweepDivider (number), sweepEnabled (boolean), sweepNegate (boolean), sweepPeriod (number), sweepShift (number), sweepTargetPeriod (number)
- `apu.square1.envelope.*`: constantVolume (boolean), counter (number), divider (number), start (boolean), volume (number)
- `apu.square1.envelope.lengthCounter.*`: counter (number), enabled (boolean), halt (boolean), newHaltValue (boolean), previousValue (number), reloadValue (number)
- `apu.square1.timer.*`: lastOutput (number), period (number), timer (number)
- `apu.square2.*`: duty (number), dutyPos (number), realPeriod (number), reloadSweep (boolean), sweepDivider (number), sweepEnabled (boolean), sweepNegate (boolean), sweepPeriod (number), sweepShift (number), sweepTargetPeriod (number)
- `apu.square2.envelope.*`: constantVolume (boolean), counter (number), divider (number), start (boolean), volume (number)
- `apu.square2.envelope.lengthCounter.*`: counter (number), enabled (boolean), halt (boolean), newHaltValue (boolean), previousValue (number), reloadValue (number)
- `apu.square2.timer.*`: lastOutput (number), period (number), timer (number)
- `apu.triangle.*`: linearControlFlag (boolean), linearCounter (number), linearCounterReload (number), linearReloadFlag (boolean), sequencePosition (number)
- `apu.triangle.lengthCounter.*`: counter (number), enabled (boolean), halt (boolean), newHaltValue (boolean), previousValue (number), reloadValue (number)
- `apu.triangle.timer.*`: lastOutput (number), period (number), timer (number)
- `controlManager.*`: pollCounter (number), writeAddr (number), writePending (number), writeValue (number)
- `controlManager.controlDevices[0].*`: strobe (boolean)
- `controlManager.controlDevices[1].*`: microphoneEnabled (boolean), stateBuffer (number), strobe (boolean)
- `cpu.*`: a (number), cycleCount (number), pc (number), ps (number), sp (number), x (number), y (number)
- `mapper.*`: chrMemoryOffset0 (number), chrMemoryOffset1 (number), chrMemoryOffset10 (number), chrMemoryOffset11 (number), chrMemoryOffset12 (number), chrMemoryOffset13 (number), chrMemoryOffset14 (number), chrMemoryOffset15 (number), chrMemoryOffset16 (number), chrMemoryOffset17 (number), chrMemoryOffset18 (number), chrMemoryOffset19 (number), chrMemoryOffset2 (number), chrMemoryOffset20 (number), chrMemoryOffset21 (number), chrMemoryOffset22 (number), chrMemoryOffset23 (number), chrMemoryOffset24 (number), chrMemoryOffset25 (number), chrMemoryOffset26 (number), chrMemoryOffset27 (number), chrMemoryOffset28 (number), chrMemoryOffset29 (number), chrMemoryOffset3 (number), chrMemoryOffset30 (number), chrMemoryOffset31 (number), chrMemoryOffset32 (number), chrMemoryOffset33 (number), chrMemoryOffset34 (number), chrMemoryOffset35 (number), chrMemoryOffset36 (number), chrMemoryOffset37 (number), chrMemoryOffset38 (number), chrMemoryOffset39 (number), chrMemoryOffset4 (number), chrMemoryOffset40 (number), chrMemoryOffset41 (number), chrMemoryOffset42 (number), chrMemoryOffset43 (number), chrMemoryOffset44 (number), chrMemoryOffset45 (number), chrMemoryOffset46 (number), chrMemoryOffset47 (number), chrMemoryOffset48 (number), chrMemoryOffset49 (number), chrMemoryOffset5 (number), chrMemoryOffset50 (number), chrMemoryOffset51 (number), chrMemoryOffset52 (number), chrMemoryOffset53 (number), chrMemoryOffset54 (number), chrMemoryOffset55 (number), chrMemoryOffset56 (number), chrMemoryOffset57 (number), chrMemoryOffset58 (number), chrMemoryOffset59 (number), chrMemoryOffset6 (number), chrMemoryOffset60 (number), chrMemoryOffset61 (number), chrMemoryOffset62 (number), chrMemoryOffset63 (number), chrMemoryOffset7 (number), chrMemoryOffset8 (number), chrMemoryOffset9 (number)
- `memoryManager.openBusHandler.*`: externalOpenBus (number), internalOpenBus (number)
- `ppu.*`: cycle (number), frameCount (number), highBitShift (number), intensifyColorBits (number), lowBitShift (number), masterClock (number), memoryReadBuffer (number), openBusDecayStamp0 (number), openBusDecayStamp1 (number), openBusDecayStamp2 (number), openBusDecayStamp3 (number), openBusDecayStamp4 (number), openBusDecayStamp5 (number), openBusDecayStamp6 (number), openBusDecayStamp7 (number), paletteRam0 (number), paletteRam1 (number), paletteRam10 (number), paletteRam11 (number), paletteRam12 (number), paletteRam13 (number), paletteRam14 (number), paletteRam15 (number), paletteRam16 (number), paletteRam17 (number), paletteRam18 (number), paletteRam19 (number), paletteRam2 (number), paletteRam20 (number), paletteRam21 (number), paletteRam22 (number), paletteRam23 (number), paletteRam24 (number), paletteRam25 (number), paletteRam26 (number), paletteRam27 (number), paletteRam28 (number), paletteRam29 (number), paletteRam3 (number), paletteRam30 (number), paletteRam31 (number), paletteRam4 (number), paletteRam5 (number), paletteRam6 (number), paletteRam7 (number), paletteRam8 (number), paletteRam9 (number), paletteRamMask (number), ppuBusAddress (number), scanline (number), secondarySpriteRam0 (number), secondarySpriteRam1 (number), secondarySpriteRam10 (number), secondarySpriteRam11 (number), secondarySpriteRam12 (number), secondarySpriteRam13 (number), secondarySpriteRam14 (number), secondarySpriteRam15 (number), secondarySpriteRam16 (number), secondarySpriteRam17 (number), secondarySpriteRam18 (number), secondarySpriteRam19 (number), secondarySpriteRam2 (number), secondarySpriteRam20 (number), secondarySpriteRam21 (number), secondarySpriteRam22 (number), secondarySpriteRam23 (number), secondarySpriteRam24 (number), secondarySpriteRam25 (number), secondarySpriteRam26 (number), secondarySpriteRam27 (number), secondarySpriteRam28 (number), secondarySpriteRam29 (number), secondarySpriteRam3 (number), secondarySpriteRam30 (number), secondarySpriteRam31 (number), secondarySpriteRam4 (number), secondarySpriteRam5 (number), secondarySpriteRam6 (number), secondarySpriteRam7 (number), secondarySpriteRam8 (number), secondarySpriteRam9 (number), spriteRamAddr (number), tmpVideoRamAddr (number), videoRamAddr (number), writeToggle (boolean), xScroll (number)
- `ppu.control.*`: backgroundPatternAddr (number), largeSprites (boolean), nmiOnVerticalBlank (boolean), spritePatternAddr (number), verticalWrite (boolean)
- `ppu.mask.*`: backgroundEnabled (boolean), backgroundMask (boolean), grayscale (boolean), intensifyBlue (boolean), intensifyGreen (boolean), intensifyRed (boolean), spriteMask (boolean), spritesEnabled (boolean)
- `ppu.statusFlags.*`: sprite0Hit (boolean), spriteOverflow (boolean), verticalBlank (boolean)

<!-- END GENERATED -->
