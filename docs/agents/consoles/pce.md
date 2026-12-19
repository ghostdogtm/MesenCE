# PC Engine / TurboGrafx-16 (and SuperGrafx, CD-ROM)

CPU: HuC6280 (65C02 superset, 7.16 MHz capable) = `Pce`. Lua CPU enum `emu.cpuType.pce`. Video: HuC6270 VDC, HuC6260 VCE.

## CPU address map (`PceMemory`, 16-bit logical bus -> 21-bit physical)

The 64 KB logical space is split into eight 8 KB windows selected by the MPR0-7 mapping registers (set with `TAM`, read with `TMA`). The usual layout:

| Logical | Physical bank | What |
|---|---|---|
| `$0000-$1FFF` | `$FF` | Hardware page: VDC (`$0000-$03FF`), VCE (`$0400`), PSG (`$0800`), timer (`$0C00`), joypad (`$1000`), IRQ control (`$1400`) |
| `$2000-$3FFF` | `$F8` | Work RAM (8 KB). Zero page is `$2000-$20FF`, hardware stack `$2100-$21FF` |
| `$4000-$FFFF` | ROM banks | Switched by the mapper registers |

Because of the mapping registers, a logical CPU address does not identify a byte: use `convertAddress` / the `:` expression operator for the absolute address, or search `PcePrgRom` directly.

## Which memory type to use

`PceWorkRam` (8 KB, normal variables), `PceSaveRam`, `PcePrgRom` (ROM scans), `PceVideoRam` (64 KB VDC VRAM), `PceSpriteRam` (SATB, 512 B), `PcePaletteRam` (VCE, 512 x 9-bit colors in 1 KB), `PceCdromRam`/`PceAdpcmRam` for CD games. `PceMemory` is the CPU view.

## Registers

- VDC (ports `$0000` address select, `$0002/$0003` data): `MAWR $00`, `MARR $01`, `VWR/VRR $02`, `CR $05` (enables/IRQs), `RCR $06` (raster compare), `BXR $07`/`BYR $08` scroll, `MWR $09` (map size), `DMA` regs `$0F-$13`.
- Joypad port `$1000`: write `$01`/`$00` sequence to select directions/buttons, read the 4 bits (0 = pressed). Buttons for `set_input`: `a` (I), `b` (II), `select`, `start` and the d-pad; see `mesen://buttons` for the exact mapping (6-button pad extras).
- `get_cpu_state`: `PC, SP, A, X, Y, PS`; `PS` bit 5 is the `T` flag (memory-to-memory ops).

## Notes

- The IRQ vectors are at `$FFF6-$FFFF` (IRQ2/BRK `$FFF6`, IRQ1 (VDC) `$FFF8`, Timer `$FFFA`, NMI `$FFFC`, RESET `$FFFE`).
- HuCard ROMs larger than 384 KB use the SF2 mapper; CD games run from CD-ROM RAM.

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `PcEngine`. CPUs: `Pce`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `PceMemory` | 65536 |
| `PcePrgRom` | 262144 |
| `PceWorkRam` | 8192 |
| `PceSaveRam` | 2048 |
| `PceCdromRam` | 65536 |
| `PceAdpcmRam` | 65536 |
| `PceVideoRam` | 65536 |
| `PceSpriteRam` | 512 |
| `PcePaletteRam` | 1024 |

### CPU registers (get_cpu_state)

- `Pce`: `PC`, `SP`, `A`, `X`, `Y`, `PS`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: clockRate (number), consoleType (string), fps (number), frameCount (number), masterClock (number), region (string)
- `cdrom.*`: activeIrqs (number), audioSampleLatch (number), bramLocked (boolean), enabledIrqs (number), latchChannelStamp (number), readRightChannel (boolean), resetRegValue (number)
- `cdrom.adpcm.*`: addressPort (number), adpcmLength (number), clocksPerSample (number), control (number), currentOutput (number), dmaControl (number), dmaWriteCounter (number), endReached (boolean), halfReached (boolean), magnitude (number), nextSampleCounter (number), nibble (boolean), playbackRate (number), playing (boolean), readAddress (number), readBuffer (number), readClockCounter (number), writeAddress (number), writeBuffer (number), writeClockCounter (number)
- `cdrom.audioFader.*`: enabled (boolean), fastFade (boolean), regValue (number), startClock (number)
- `cdrom.audioPlayer.*`: clockCounter (number), currentSample (number), currentSector (number), endSector (number), irqCounter (number), leftSample (number), nextSubcodeSector (number), rightSample (number), seekDelay (number), startSector (number), subcodePosition (number), subcodeSector (number)
- `cdrom.scsi.*`: ackClearCounter (number), dataPort (number), messageDone (boolean), readDataPort (number), readSectorCounter (number), sector (number), sectorsToRead (number), signals[0] (boolean), signals[1] (boolean), signals[2] (boolean), signals[3] (boolean), signals[4] (boolean), signals[5] (boolean), signals[6] (boolean), signals[7] (boolean), signals[8] (boolean), stateChanged (boolean), updateCounter (number)
- `controlManager.*`: pollCounter (number)
- `controlManager.controlDevices[0].*`: strobe (boolean)
- `controlManager.controlDevices[1].*`: disableInput (boolean), selectDPad (boolean), strobe (boolean)
- `cpu.*`: a (number), cycleCount (number), pc (number), ps (number), sp (number), x (number), y (number)
- `memoryManager.*`: activeIrqs (number), cycleCount (number), disabledIrqs (number), fastCpuSpeed (boolean), ioBuffer (number), mprReadBuffer (number), mpr[0] (number), mpr[1] (number), mpr[2] (number), mpr[3] (number), mpr[4] (number), mpr[5] (number), mpr[6] (number), mpr[7] (number)
- `psg.*`: channelSelect (number), leftVolume (number), lfoControl (number), lfoFrequency (number), rightVolume (number)
- `psg.channels[0].*`: amplitude (number), currentOutput (number), ddaEnabled (boolean), ddaOutputValue (number), enabled (boolean), frequency (number), leftVolume (number), noiseEnabled (boolean), noiseFrequency (number), noiseLfsr (number), noiseOutput (number), noiseTimer (number), rightVolume (number), timer (number), waveAddr (number), waveData0 (number), waveData1 (number), waveData10 (number), waveData11 (number), waveData12 (number), waveData13 (number), waveData14 (number), waveData15 (number), waveData16 (number), waveData17 (number), waveData18 (number), waveData19 (number), waveData2 (number), waveData20 (number), waveData21 (number), waveData22 (number), waveData23 (number), waveData24 (number), waveData25 (number), waveData26 (number), waveData27 (number), waveData28 (number), waveData29 (number), waveData3 (number), waveData30 (number), waveData31 (number), waveData4 (number), waveData5 (number), waveData6 (number), waveData7 (number), waveData8 (number), waveData9 (number)
- `psg.channels[1].*`: amplitude (number), currentOutput (number), ddaEnabled (boolean), ddaOutputValue (number), enabled (boolean), frequency (number), leftVolume (number), noiseEnabled (boolean), noiseFrequency (number), noiseLfsr (number), noiseOutput (number), noiseTimer (number), rightVolume (number), timer (number), waveAddr (number), waveData0 (number), waveData1 (number), waveData10 (number), waveData11 (number), waveData12 (number), waveData13 (number), waveData14 (number), waveData15 (number), waveData16 (number), waveData17 (number), waveData18 (number), waveData19 (number), waveData2 (number), waveData20 (number), waveData21 (number), waveData22 (number), waveData23 (number), waveData24 (number), waveData25 (number), waveData26 (number), waveData27 (number), waveData28 (number), waveData29 (number), waveData3 (number), waveData30 (number), waveData31 (number), waveData4 (number), waveData5 (number), waveData6 (number), waveData7 (number), waveData8 (number), waveData9 (number)
- `psg.channels[2].*`: amplitude (number), currentOutput (number), ddaEnabled (boolean), ddaOutputValue (number), enabled (boolean), frequency (number), leftVolume (number), noiseEnabled (boolean), noiseFrequency (number), noiseLfsr (number), noiseOutput (number), noiseTimer (number), rightVolume (number), timer (number), waveAddr (number), waveData0 (number), waveData1 (number), waveData10 (number), waveData11 (number), waveData12 (number), waveData13 (number), waveData14 (number), waveData15 (number), waveData16 (number), waveData17 (number), waveData18 (number), waveData19 (number), waveData2 (number), waveData20 (number), waveData21 (number), waveData22 (number), waveData23 (number), waveData24 (number), waveData25 (number), waveData26 (number), waveData27 (number), waveData28 (number), waveData29 (number), waveData3 (number), waveData30 (number), waveData31 (number), waveData4 (number), waveData5 (number), waveData6 (number), waveData7 (number), waveData8 (number), waveData9 (number)
- `psg.channels[3].*`: amplitude (number), currentOutput (number), ddaEnabled (boolean), ddaOutputValue (number), enabled (boolean), frequency (number), leftVolume (number), noiseEnabled (boolean), noiseFrequency (number), noiseLfsr (number), noiseOutput (number), noiseTimer (number), rightVolume (number), timer (number), waveAddr (number), waveData0 (number), waveData1 (number), waveData10 (number), waveData11 (number), waveData12 (number), waveData13 (number), waveData14 (number), waveData15 (number), waveData16 (number), waveData17 (number), waveData18 (number), waveData19 (number), waveData2 (number), waveData20 (number), waveData21 (number), waveData22 (number), waveData23 (number), waveData24 (number), waveData25 (number), waveData26 (number), waveData27 (number), waveData28 (number), waveData29 (number), waveData3 (number), waveData30 (number), waveData31 (number), waveData4 (number), waveData5 (number), waveData6 (number), waveData7 (number), waveData8 (number), waveData9 (number)
- `psg.channels[4].*`: amplitude (number), currentOutput (number), ddaEnabled (boolean), ddaOutputValue (number), enabled (boolean), frequency (number), leftVolume (number), noiseEnabled (boolean), noiseFrequency (number), noiseLfsr (number), noiseOutput (number), noiseTimer (number), rightVolume (number), timer (number), waveAddr (number), waveData0 (number), waveData1 (number), waveData10 (number), waveData11 (number), waveData12 (number), waveData13 (number), waveData14 (number), waveData15 (number), waveData16 (number), waveData17 (number), waveData18 (number), waveData19 (number), waveData2 (number), waveData20 (number), waveData21 (number), waveData22 (number), waveData23 (number), waveData24 (number), waveData25 (number), waveData26 (number), waveData27 (number), waveData28 (number), waveData29 (number), waveData3 (number), waveData30 (number), waveData31 (number), waveData4 (number), waveData5 (number), waveData6 (number), waveData7 (number), waveData8 (number), waveData9 (number)
- `psg.channels[5].*`: amplitude (number), currentOutput (number), ddaEnabled (boolean), ddaOutputValue (number), enabled (boolean), frequency (number), leftVolume (number), noiseEnabled (boolean), noiseFrequency (number), noiseLfsr (number), noiseOutput (number), noiseTimer (number), rightVolume (number), timer (number), waveAddr (number), waveData0 (number), waveData1 (number), waveData10 (number), waveData11 (number), waveData12 (number), waveData13 (number), waveData14 (number), waveData15 (number), waveData16 (number), waveData17 (number), waveData18 (number), waveData19 (number), waveData2 (number), waveData20 (number), waveData21 (number), waveData22 (number), waveData23 (number), waveData24 (number), waveData25 (number), waveData26 (number), waveData27 (number), waveData28 (number), waveData29 (number), waveData3 (number), waveData30 (number), waveData31 (number), waveData4 (number), waveData5 (number), waveData6 (number), waveData7 (number), waveData8 (number), waveData9 (number)
- `timer.*`: counter (number), enabled (boolean), reloadValue (number), scaler (number)
- `vce.*`: clockDivider (number), grayscale (boolean), palAddr (number), scanlineCount (number)
- `vdc.*`: backgroundEnabled (boolean), bgScrollYUpdatePending (boolean), blockDst (number), blockLen (number), blockSrc (number), burstModeEnabled (boolean), currentReg (number), decrementDst (boolean), decrementSrc (boolean), enableCollisionIrq (boolean), enableOverflowIrq (boolean), enableScanlineIrq (boolean), enableVerticalBlankIrq (boolean), frameCount (number), hclock (number), memAddrRead (number), memAddrWrite (number), nextBackgroundEnabled (boolean), nextSpritesEnabled (boolean), outputHorizontalSync (boolean), outputVerticalSync (boolean), rasterCompareRegister (number), rcrCounter (number), readBuffer (number), repeatSatbTransfer (boolean), satbBlockSrc (number), satbTransferDone (boolean), satbTransferNextWordCounter (number), satbTransferOffset (number), satbTransferPending (boolean), satbTransferRunning (boolean), scanline (number), scanlineDetected (boolean), sprite0Hit (boolean), spriteOverflow (boolean), spritesEnabled (boolean), verticalBlank (boolean), vramAddrIncrement (number), vramData (number), vramSatbIrqEnabled (boolean), vramTransferDone (boolean), vramVramIrqEnabled (boolean)
- `vdc.hvLatch.*`: bgScrollX (number), bgScrollY (number), cgMode (boolean), columnCount (number), horizDisplayEnd (number), horizDisplayStart (number), horizDisplayWidth (number), horizSyncWidth (number), rowCount (number), spriteAccessMode (number), vertDisplayStart (number), vertDisplayWidth (number), vertEndPosVcr (number), vertSyncWidth (number), vramAccessMode (number)
- `vdc.hvReg.*`: bgScrollX (number), bgScrollY (number), cgMode (boolean), columnCount (number), horizDisplayEnd (number), horizDisplayStart (number), horizDisplayWidth (number), horizSyncWidth (number), rowCount (number), spriteAccessMode (number), vertDisplayStart (number), vertDisplayWidth (number), vertEndPosVcr (number), vertSyncWidth (number), vramAccessMode (number)
- `vpc.*`: hasIrqVdc1 (boolean), hasIrqVdc2 (boolean), priority1 (number), priority2 (number), stToVdc2Mode (boolean), window1 (number), window2 (number)
- `vpc.windowCfg[0].*`: vdc1Enabled (boolean), vdc2Enabled (boolean)
- `vpc.windowCfg[1].*`: vdc1Enabled (boolean), vdc2Enabled (boolean)
- `vpc.windowCfg[2].*`: vdc1Enabled (boolean), vdc2Enabled (boolean)
- `vpc.windowCfg[3].*`: vdc1Enabled (boolean), vdc2Enabled (boolean)

<!-- END GENERATED -->
