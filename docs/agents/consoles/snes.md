# SNES / Super Famicom

CPU: Ricoh 5A22 (65C816) = `Snes` (S-CPU), audio CPU `Spc` (SPC700) with its own 64 KB. Coprocessors (SA-1, Super FX/GSU, CX4, DSP-n, ST018) appear as extra CPUs when the cartridge has them. Resolution 256x224 (or 239; interlace/hi-res modes exist). Lua CPU enum `emu.cpuType.snes`, `emu.cpuType.spc`.

## CPU address map (`SnesMemory`, 24-bit bus `$000000-$FFFFFF`)

| Range | What |
|---|---|
| banks `$00-$3F` and `$80-$BF`, `$0000-$1FFF` | First 8 KB of WRAM (mirror of `$7E0000-$7E1FFF`) |
| same banks, `$2100-$213F` | PPU registers (B-bus) |
| same banks, `$2140-$2143` | APU (SPC700) communication ports |
| same banks, `$2180-$2183` | WRAM access port |
| same banks, `$4016/$4017`, `$4200-$421F` | Joypad (manual) and CPU registers: `$4200` NMITIMEN, `$4210` RDNMI, `$4212` HVBJOY, `$4218-$421F` auto-read joypads |
| same banks, `$4300-$437F` | DMA/HDMA channels |
| `$7E0000-$7FFFFF` | WRAM, 128 KB (`SnesWorkRam`) - **game variables live here** |
| ROM | LoROM: `$8000-$FFFF` of banks `$00-$7D` (ROM is `$8000`-based, 32 KB per bank); HiROM: `$C00000-$FFFFFF` (and `$8000-$FFFF` mirrors). SRAM at `$70-$7D:$0000-$7FFF` (LoROM) or `$20-$3F:$6000-$7FFF` (HiROM) |
| Vectors | Native: NMI `$00FFEA`, IRQ `$00FFEE`; emulation: RESET `$00FFFC`. The internal header is at `$FFC0` (LoROM `$7FC0` in the file) |

## Which memory type to use

- `SnesWorkRam` - 128 KB WRAM: use for **memory search / snapshots / variable hunting** (addresses are offsets `$00000-$1FFFF`, i.e. `$7E0000` + offset).
- `SnesMemory` - full 24-bit CPU bus (registers, mirrors, ROM). Use full addresses like `0x7E0010`.
- `SnesPrgRom` - the ROM without copier header; `search_bytes` / text hunting. `SnesVideoRam` (64 KB), `SnesCgRam` (512 B palette, 15-bit BGR), `SnesSpriteRam` (544 B OAM), `SnesRegister` (register space), `SpcMemory`/`SpcRam`/`SpcRom`/`SpcDspRegisters` for the sound CPU.
- Lua: `emu.memType.snesMemory`, `snesWorkRam`, `snesVideoRam`, `snesCgRam`, `snesSpriteRam`, `snesPrgRom`, `spcRam`.

## 65816 register notes

`get_cpu_state` shows `PC, SP, A, X, Y, PS, D, DB` (and `K`/program bank is part of the 24-bit `PC`). Register widths depend on the `m`/`x` flags in `PS` (bit 5 / bit 4): the disassembler tracks them; when disassembling a routine out of context, check the flags first or the immediate operand sizes will be wrong. Expression tokens: see the SNES table in [expression-tokens.md](../reference/expression-tokens.md).

## Notes

- Buttons for `set_input`: `a b x y l r select start up down left right`.
- NMI (vblank) handler address is read from the vector table; set a breakpoint there to find per-frame logic. HDMA and DMA are set up through `$43xx`.
- Super Game Boy carts also expose a `Gameboy` CPU.

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `Snes`. CPUs: `Snes`, `Spc`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `SnesMemory` | 16777216 |
| `SpcMemory` | 65536 |
| `SnesPrgRom` | 32768 |
| `SnesWorkRam` | 131072 |
| `SnesVideoRam` | 65536 |
| `SnesSpriteRam` | 544 |
| `SnesCgRam` | 512 |
| `SnesRegister` | 65536 |
| `SpcRam` | 65536 |
| `SpcRom` | 64 |
| `SpcDspRegisters` | 128 |

### CPU registers (get_cpu_state)

- `Snes`: `PC`, `SP`, `A`, `X`, `Y`, `PS`, `D`, `DB`
- `Spc`: `PC`, `SP`, `A`, `X`, `Y`, `PS`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: fps (number), frameCount (number), masterClock (number), region (string)
- `dmaController.*`: dmaClockCounter (number), dmaPending (boolean), dmaStartDelay (boolean), hdmaChannels (number), hdmaInitPending (boolean), hdmaPending (boolean), needToProcess (boolean), stoppedHdmaChannels (number)
- `dmaController.channel[4].*`: hdmaTableAddress (number), invertDirection (boolean), srcAddress (number), srcBank (number), transferMode (number), transferSize (number), unusedControlFlag (boolean), unusedRegister (number)
- `dmaController.channel[5].*`: decrement (boolean), destAddress (number), dmaActive (boolean), doTransfer (boolean), fixedTransfer (boolean), hdmaBank (number), hdmaIndirectAddressing (boolean), hdmaLineCounterAndRepeat (number), hdmaTableAddress (number), invertDirection (boolean), srcAddress (number), srcBank (number), transferMode (number), transferSize (number), unusedControlFlag (boolean), unusedRegister (number)
- `dmaController.channel[6].*`: decrement (boolean), destAddress (number), dmaActive (boolean), doTransfer (boolean), fixedTransfer (boolean), hdmaBank (number), hdmaIndirectAddressing (boolean), hdmaLineCounterAndRepeat (number), hdmaTableAddress (number), invertDirection (boolean), srcAddress (number), srcBank (number), transferMode (number), transferSize (number), unusedControlFlag (boolean), unusedRegister (number)
- `dmaController.channel[7].*`: decrement (boolean), destAddress (number), dmaActive (boolean), doTransfer (boolean), fixedTransfer (boolean), hdmaBank (number), hdmaIndirectAddressing (boolean), hdmaLineCounterAndRepeat (number), hdmaTableAddress (number), invertDirection (boolean), srcAddress (number), srcBank (number), transferMode (number), transferSize (number), unusedControlFlag (boolean), unusedRegister (number)
- `internalRegisters.*`: autoReadActive (boolean), autoReadClockStart (number), autoReadDisabled (boolean), autoReadNextClock (number), autoReadPort1Value (number), autoReadPort2Value (number), controllerData[0] (number), controllerData[1] (number), controllerData[2] (number), controllerData[3] (number), enableAutoJoypadRead (boolean), enableFastRom (boolean), enableHorizontalIrq (boolean), enableNmi (boolean), enableVerticalIrq (boolean), hCounter (number), horizontalTimer (number), ioPortOutput (number), irqFlag (boolean), irqLevel (boolean), needIrq (number), nmiFlag (boolean), vCounter (number), verticalTimer (number)
- `internalRegisters.aluMulDiv.*`: divCounter (number), divResult (number), dividend (number), divisor (number), multCounter (number), multOperand1 (number), multOperand2 (number), multOrRemainderResult (number), prevCpuCycle (number), shift (number)
- `memoryManager.*`: cpuSpeed (number), dramRefreshPosition (number), hClock (number), masterClock (number), nextEventClock (number), openBus (number)
- `memoryManager.registerHandlerB.*`: wramPosition (number)
- `ppu.*`: bgMode (number), cgramAddress (number), cgramAddressLatch (boolean), cgramWriteBuffer (number), colorMathAddSubscreen (boolean), colorMathEnabled (number), colorMathHalveResult (boolean), colorMathSubtractMode (boolean), directColorMode (boolean), enableOamPriority (boolean), extBgEnabled (boolean), fixedColor (number), forcedBlank (boolean), frameCount (number), hScrollLatchValue (number), hiResMode (boolean), hvScrollLatchValue (number), internalCgramAddress (number), internalOamAddress (number), mainScreenLayers (number), mode1Bg3Priority (boolean), mosaicEnabled (number), mosaicSize (number), oamAddressOffset (number), oamBaseAddress (number), oamMode (number), oamRamAddress (number), oamWriteBuffer (number), objInterlace (boolean), overscanMode (boolean), ppu1OpenBus (number), ppu2OpenBus (number), rangeOver (boolean), scanline (number), screenBrightness (number), screenInterlace (boolean), subScreenLayers (number), timeOver (boolean), vramAddrIncrementOnSecondReg (boolean), vramAddress (number), vramAddressRemapping (number), vramIncrementValue (number), vramReadBuffer (number), windowMaskMain[0] (boolean), windowMaskMain[1] (boolean), windowMaskMain[2] (boolean), windowMaskMain[3] (boolean), windowMaskMain[4] (boolean), windowMaskSub[0] (boolean), windowMaskSub[1] (boolean), windowMaskSub[2] (boolean), windowMaskSub[3] (boolean), windowMaskSub[4] (boolean)
- `ppu.layers[0].*`: chrAddress (number), doubleHeight (boolean), doubleWidth (boolean), hscroll (number), largeTiles (boolean), tilemapAddress (number), vscroll (number)
- `ppu.layers[1].*`: chrAddress (number), doubleHeight (boolean), doubleWidth (boolean), hscroll (number), largeTiles (boolean), tilemapAddress (number), vscroll (number)
- `ppu.layers[2].*`: chrAddress (number), doubleHeight (boolean), doubleWidth (boolean), hscroll (number), largeTiles (boolean), tilemapAddress (number), vscroll (number)
- `ppu.layers[3].*`: chrAddress (number), doubleHeight (boolean), doubleWidth (boolean), hscroll (number), largeTiles (boolean), tilemapAddress (number), vscroll (number)
- `ppu.mode7.*`: centerX (number), centerY (number), fillWithTile0 (boolean), horizontalMirroring (boolean), hscroll (number), largeMap (boolean), matrix[0] (number), matrix[1] (number), matrix[2] (number), matrix[3] (number), valueLatch (number), verticalMirroring (boolean), vscroll (number)
- `ppu.window[0].*`: activeLayers[0] (boolean), activeLayers[1] (boolean), activeLayers[2] (boolean), activeLayers[3] (boolean), activeLayers[4] (boolean), activeLayers[5] (boolean), invertedLayers[0] (boolean), invertedLayers[1] (boolean), invertedLayers[2] (boolean), invertedLayers[3] (boolean), invertedLayers[4] (boolean), invertedLayers[5] (boolean), left (number), right (number)
- `ppu.window[1].*`: activeLayers[0] (boolean), activeLayers[1] (boolean), activeLayers[2] (boolean), activeLayers[3] (boolean), activeLayers[4] (boolean), activeLayers[5] (boolean), invertedLayers[0] (boolean), invertedLayers[1] (boolean), invertedLayers[2] (boolean), invertedLayers[3] (boolean), invertedLayers[4] (boolean), invertedLayers[5] (boolean), left (number), right (number)
- `spc.*`: a (number), clockRatio (number), cpuRegs[0] (number), cpuRegs[1] (number), cpuRegs[2] (number), cpuRegs[3] (number), cycle (number), dspReg (number), externalSpeed (number), internalSpeed (number), outputReg[0] (number), outputReg[1] (number), outputReg[2] (number), outputReg[3] (number), pc (number), ps (number), ramReg[0] (number), ramReg[1] (number), romEnabled (boolean), sp (number), timersDisabled (boolean), timersEnabled (boolean), writeEnabled (boolean), x (number), y (number)
- `spc.dsp.*`: adsr1 (number), brrData (number), brrHeader (number), brrNextAddress (number), counter (number), dirSampleTableAddress (number), echoEnabled (boolean), echoHistory0 (number), echoHistory1 (number), echoHistory10 (number), echoHistory11 (number), echoHistory12 (number), echoHistory13 (number), echoHistory14 (number), echoHistory15 (number), echoHistory2 (number), echoHistory3 (number), echoHistory4 (number), echoHistory5 (number), echoHistory6 (number), echoHistory7 (number), echoHistory8 (number), echoHistory9 (number), echoHistoryPos (number), echoIn0 (number), echoIn1 (number), echoLength (number), echoOffset (number), echoOn (number), echoOut0 (number), echoOut1 (number), echoPointer (number), echoRingBufferAddress (number), envRegBuffer (number), everyOtherSample (number), keyOff (number), keyOn (number), looped (number), newKeyOn (number), noiseLfsr (number), noiseOn (number), outRegBuffer (number), outSamples0 (number), outSamples1 (number), pitch (number), pitchModulationOn (number), sampleAddress (number), sourceNumber (number), step (number), voiceEndBuffer (number), voiceOutput (number)
- `spc.dsp.voices[0].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[1].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[2].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[3].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[4].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[5].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[6].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.dsp.voices[7].*`: brrAddress (number), brrOffset (number), bufferPos (number), envOut (number), envVolume (number), interpolationPos (number), keyOnDelay (number), prevCalculatedEnv (number), sampleBuffer0 (number), sampleBuffer1 (number), sampleBuffer10 (number), sampleBuffer11 (number), sampleBuffer2 (number), sampleBuffer3 (number), sampleBuffer4 (number), sampleBuffer5 (number), sampleBuffer6 (number), sampleBuffer7 (number), sampleBuffer8 (number), sampleBuffer9 (number), voiceBit (number)
- `spc.timer0.*`: enabled (boolean), output (number), prevStage1 (number), stage0 (number), stage1 (number), stage2 (number), target (number), timersEnabled (boolean)
- `spc.timer1.*`: enabled (boolean), output (number), prevStage1 (number), stage0 (number), stage1 (number), stage2 (number), target (number), timersEnabled (boolean)
- `spc.timer2.*`: enabled (boolean), output (number), prevStage1 (number), stage0 (number), stage1 (number), stage2 (number), target (number), timersEnabled (boolean)

<!-- END GENERATED -->
