# Game Boy Advance

CPU: ARM7TDMI (ARM and Thumb instruction sets) = `Gba`, 240x160 pixels. Lua CPU enum `emu.cpuType.gba`. Needs a BIOS (the GUI/headless firmware folder) - without it the emulator falls back to a built-in replacement when available.

## CPU address map (`GbaMemory`, 32-bit bus; types below are the useful windows)

| Range | What | Type |
|---|---|---|
| `0x00000000-0x00003FFF` | BIOS | `GbaBootRom` |
| `0x02000000-0x0203FFFF` | External work RAM (256 KB) | `GbaExtWorkRam` |
| `0x03000000-0x03007FFF` | Internal work RAM (32 KB, fast) | `GbaIntWorkRam` |
| `0x04000000-0x040003FE` | I/O registers | `GbaMemory` |
| `0x05000000-0x050003FF` | Palette RAM (BG 256 colors + OBJ 256 colors, 15-bit BGR) | `GbaPaletteRam` |
| `0x06000000-0x06017FFF` | Video RAM (96 KB) | `GbaVideoRam` |
| `0x07000000-0x070003FF` | OAM (128 sprites x 8 bytes) | `GbaSpriteRam` |
| `0x08000000-0x0DFFFFFF` | Cartridge ROM (up to 32 MB, 3 mirrors/wait-state regions) | `GbaPrgRom` |
| `0x0E000000-` | Cartridge save (SRAM/Flash/EEPROM) | `GbaSaveRam` |

Variable hunting: `GbaIntWorkRam` and `GbaExtWorkRam` (offsets from the start of each region, or use `GbaMemory` with the full address).

## Important registers (`0x04000000 +`)

| Offset | Name | Notes |
|---|---|---|
| `0x000` | DISPCNT | bits 0-2 video mode, bit 4 page, bits 8-12 enable BG0-3/OBJ |
| `0x004` | DISPSTAT | VBlank/HBlank/VCount flags and IRQ enables |
| `0x006` | VCOUNT | current scanline (160-227 = VBlank) |
| `0x008-0x00E` | BG0CNT-BG3CNT | priority, tile/map base, size |
| `0x130` | KEYINPUT | 0 = pressed: bit 0 A, 1 B, 2 Select, 3 Start, 4 Right, 5 Left, 6 Up, 7 Down, 8 R, 9 L |
| `0x200`, `0x202`, `0x208` | IE, IF, IME | Interrupt enable / flags / master enable |
| `0x0B0-0x0DE` | DMA0-3 | source, destination, count/control |
| `0x100-0x10E` | TM0-3 | timers |

Buttons for `set_input`: `a b l r select start up down left right`.

## Notes

- Registers shown by `get_cpu_state`: `R0-R15` plus `SP/LR/PC` aliases and `CPSR` (bit 5 = Thumb state). Disassembly depends on ARM/Thumb mode; give `disassemble` an address in the right mode or let it follow the CPSR.
- Games usually wait for VBlank via `VBlankIntrWait` (BIOS SWI) - look for `swi 5`.
- `emu.getState()` has `ppu.*`, `dma.*`, `timer.*`, `memoryManager.*` groups (see below).

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `Gba`. CPUs: `Gba`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `GbaMemory` | 268435456 |
| `GbaPrgRom` | 4194304 |
| `GbaBootRom` | 16384 |
| `GbaSaveRam` | 8192 |
| `GbaIntWorkRam` | 32768 |
| `GbaExtWorkRam` | 262144 |
| `GbaVideoRam` | 98304 |
| `GbaSpriteRam` | 1024 |
| `GbaPaletteRam` | 1024 |

### CPU registers (get_cpu_state)

- `Gba`: `PC`, `SP`, `R0`, `R1`, `R2`, `R3`, `R4`, `R5`, `R6`, `R7`, `R8`, `R9`, `R10`, `R11`, `R12`, `R13`, `R14`, `R15`, `LR`, `CPSR`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: clockRate (number), consoleType (string), fps (number), frameCount (number), masterClock (number), region (string)
- `apu.*`: apuEnabled (boolean), bias (number), dmaSampleA (number), dmaSampleB (number), dmaSoundControl (number), enableLeftA (boolean), enableLeftB (boolean), enableLeftNoise (number), enableLeftSq1 (number), enableLeftSq2 (number), enableLeftWave (number), enableRightA (boolean), enableRightB (boolean), enableRightNoise (number), enableRightSq1 (number), enableRightSq2 (number), enableRightWave (number), enabledGb (number), frameSequenceStep (number), gbVolume (number), leftVolume (number), rightVolume (number), samplingRate (number), timerA (number), timerB (number), volumeA (number), volumeB (number), volumeControl (number)
- `apu.noise.*`: divisor (number), enabled (boolean), envPeriod (number), envRaiseVolume (boolean), envStopped (boolean), envTimer (number), envVolume (number), length (number), lengthEnabled (boolean), output (number), periodShift (number), shiftRegister (number), shortWidthMode (boolean), timer (number), volume (number)
- `apu.square1.*`: duty (number), dutyPos (number), enabled (boolean), envPeriod (number), envRaiseVolume (boolean), envStopped (boolean), envTimer (number), envVolume (number), frequency (number), length (number), lengthEnabled (boolean), output (number), sweepEnabled (boolean), sweepFreq (number), sweepNegate (boolean), sweepNegateCalcDone (boolean), sweepPeriod (number), sweepShift (number), sweepTimer (number), sweepUpdateDelay (number), timer (number), volume (number)
- `apu.square2.*`: duty (number), dutyPos (number), enabled (boolean), envPeriod (number), envRaiseVolume (boolean), envStopped (boolean), envTimer (number), envVolume (number), frequency (number), length (number), lengthEnabled (boolean), output (number), sweepEnabled (boolean), sweepFreq (number), sweepNegate (boolean), sweepNegateCalcDone (boolean), sweepPeriod (number), sweepShift (number), sweepTimer (number), sweepUpdateDelay (number), timer (number), volume (number)
- `apu.wave.*`: dacEnabled (boolean), doubleLength (boolean), enabled (boolean), frequency (number), length (number), lengthEnabled (boolean), output (number), overrideVolume (boolean), position (number), ram0 (number), ram1 (number), ram10 (number), ram11 (number), ram12 (number), ram13 (number), ram14 (number), ram15 (number), ram16 (number), ram17 (number), ram18 (number), ram19 (number), ram2 (number), ram20 (number), ram21 (number), ram22 (number), ram23 (number), ram24 (number), ram25 (number), ram26 (number), ram27 (number), ram28 (number), ram29 (number), ram3 (number), ram30 (number), ram31 (number), ram4 (number), ram5 (number), ram6 (number), ram7 (number), ram8 (number), ram9 (number), sampleBuffer (number), selectedBank (number), timer (number), volume (number)
- `cart.eeprom.*`: address (number), addressSize (number), counter (number), len (number), maxAddress (number), writeData (number)
- `controlManager.*`: activeKeys (number), keyControl (number), pollCounter (number)
- `controlManager.controlDevices[0].*`: strobe (boolean)
- `controlManager.controlDevices[1].*`: strobe (boolean)
- `cpu.*`: abortRegs0 (number), abortRegs1 (number), cycleCount (number), fiqRegs0 (number), fiqRegs1 (number), fiqRegs2 (number), fiqRegs3 (number), fiqRegs4 (number), fiqRegs5 (number), fiqRegs6 (number), frozen (boolean), hasPendingIrq (boolean), irqRegs0 (number), irqRegs1 (number), ldmGlitch (number), r0 (number), r1 (number), r10 (number), r11 (number), r12 (number), r13 (number), r14 (number), r15 (number), r2 (number), r3 (number), r4 (number), r5 (number), r6 (number), r7 (number), r8 (number), r9 (number), stopped (boolean), supervisorRegs0 (number), supervisorRegs1 (number), undefinedRegs0 (number), undefinedRegs1 (number), userRegs0 (number), userRegs1 (number), userRegs2 (number), userRegs3 (number), userRegs4 (number), userRegs5 (number), userRegs6 (number)
- `cpu.abortSpsr.*`: carry (boolean), fiqDisable (boolean), irqDisable (boolean), negative (boolean), overflow (boolean), thumb (boolean), zero (boolean)
- `cpu.cpsr.*`: carry (boolean), fiqDisable (boolean), irqDisable (boolean), negative (boolean), overflow (boolean), thumb (boolean), zero (boolean)
- `cpu.fiqSpsr.*`: carry (boolean), fiqDisable (boolean), irqDisable (boolean), negative (boolean), overflow (boolean), thumb (boolean), zero (boolean)
- `cpu.irqSpsr.*`: carry (boolean), fiqDisable (boolean), irqDisable (boolean), negative (boolean), overflow (boolean), thumb (boolean), zero (boolean)
- `cpu.pipeline.*`: mode (number), reloadRequested (boolean)
- `cpu.pipeline.decode.*`: address (number), opCode (number)
- `cpu.pipeline.execute.*`: address (number), opCode (number)
- `cpu.pipeline.fetch.*`: address (number), opCode (number)
- `cpu.supervisorSpsr.*`: carry (boolean), fiqDisable (boolean), irqDisable (boolean), negative (boolean), overflow (boolean), thumb (boolean), zero (boolean)
- `cpu.undefinedSpsr.*`: carry (boolean), fiqDisable (boolean), irqDisable (boolean), negative (boolean), overflow (boolean), thumb (boolean), zero (boolean)
- `dmaController.ch[0].*`: control (number), destination (number), length (number), source (number)
- `dmaController.ch[1].*`: control (number), destination (number), length (number), source (number)
- `dmaController.ch[2].*`: control (number), destination (number), length (number), source (number)
- `dmaController.ch[3].*`: control (number), destination (number), length (number), source (number)
- `memoryManager.*`: ie (number), if (number), ime (number), masterClock (number), newIE (number), newIF (number), newIME (number), prefetchEnabled (boolean), waitControl (number)
- `ppu.*`: allowHblankOamAccess (boolean), bgMode (number), bgMosaicSizeX (number), bgMosaicSizeY (number), blendMain0 (boolean), blendMain1 (boolean), blendMain2 (boolean), blendMain3 (boolean), blendMain4 (boolean), blendMain5 (boolean), blendMainCoefficient (number), blendMainControl (number), blendSub0 (boolean), blendSub1 (boolean), blendSub2 (boolean), blendSub3 (boolean), blendSub4 (boolean), blendSub5 (boolean), blendSubCoefficient (number), blendSubControl (number), brightness (number), control (number), control2 (number), cycle (number), dispStat (number), displayFrameSelect (boolean), forcedBlank (boolean), forcedBlankDisableTimer (number), frameCount (number), hblankIrqEnabled (boolean), lyc (number), objEnableTimer (number), objLayerEnabled (boolean), objMosaicSizeX (number), objMosaicSizeY (number), objVramMappingOneDimension (boolean), objWindowControl (number), objWindowEnabled (boolean), outWindowControl (number), scanline (number), scanlineIrqEnabled (boolean), stereoscopicEnabled (boolean), vblankIrqEnabled (boolean), window0Control (number), window0Enabled (boolean), window1Control (number), window1Enabled (boolean)
- `ppu.bgLayers[0].*`: bpp8Mode (boolean), control (number), disableTimer (number), doubleHeight (boolean), doubleWidth (boolean), enableTimer (number), enabled (boolean), mosaic (boolean), priority (number), screenSize (number), scrollX (number), scrollY (number), tilemapAddr (number), tilesetAddr (number), wrapAround (boolean)
- `ppu.bgLayers[1].*`: bpp8Mode (boolean), control (number), disableTimer (number), doubleHeight (boolean), doubleWidth (boolean), enableTimer (number), enabled (boolean), mosaic (boolean), priority (number), screenSize (number), scrollX (number), scrollY (number), tilemapAddr (number), tilesetAddr (number), wrapAround (boolean)
- `ppu.bgLayers[2].*`: bpp8Mode (boolean), control (number), disableTimer (number), doubleHeight (boolean), doubleWidth (boolean), enableTimer (number), enabled (boolean), mosaic (boolean), priority (number), screenSize (number), scrollX (number), scrollY (number), tilemapAddr (number), tilesetAddr (number), wrapAround (boolean)
- `ppu.bgLayers[3].*`: bpp8Mode (boolean), control (number), disableTimer (number), doubleHeight (boolean), doubleWidth (boolean), enableTimer (number), enabled (boolean), mosaic (boolean), priority (number), screenSize (number), scrollX (number), scrollY (number), tilemapAddr (number), tilesetAddr (number), wrapAround (boolean)
- `ppu.transform[0].*`: latchOriginX (number), latchOriginY (number), matrix[0] (number), matrix[1] (number), matrix[2] (number), matrix[3] (number), needInit (boolean), originX (number), originY (number), pendingUpdateX (boolean), pendingUpdateY (boolean)
- `ppu.transform[1].*`: latchOriginX (number), latchOriginY (number), matrix[0] (number), matrix[1] (number), matrix[2] (number), matrix[3] (number), needInit (boolean), originX (number), originY (number), pendingUpdateX (boolean), pendingUpdateY (boolean)
- `ppu.window[0].*`: bottomY (number), leftX (number), rightX (number), topY (number)
- `ppu.window[1].*`: bottomY (number), leftX (number), rightX (number), topY (number)
- `serial.*`: control (number), data0 (number), data1 (number), data2 (number), data3 (number), joyControl (number), joyReceive (number), joySend (number), joyStatus (number), mode (number), sendData (number)
- `timer.timer[0].*`: control (number), reloadValue (number), timer (number)
- `timer.timer[1].*`: control (number), reloadValue (number), timer (number)
- `timer.timer[2].*`: control (number), reloadValue (number), timer (number)
- `timer.timer[3].*`: control (number), reloadValue (number), timer (number)

<!-- END GENERATED -->
