# WonderSwan / WonderSwan Color

CPU: NEC V30MZ (x86-compatible 16-bit, 20-bit address bus) = `Ws`. Resolution 224x144 (rotated for some games). Lua CPU enum `emu.cpuType.ws`.

## CPU address map (`WsMemory`, 1 MB, segment:offset -> `segment * 16 + offset`)

| Physical range | What |
|---|---|
| `0x00000-0x03FFF` | Internal RAM, 16 KB (WS) - 64 KB (`0x00000-0x0FFFF`) on WonderSwan Color; contains tile data, palettes (color: palette RAM at `0xFE00`), screen maps and sprite table that the display reads directly |
| `0x10000-0x1FFFF` | Cartridge SRAM bank (switched) |
| `0x20000-0xFFFFF` | Cartridge ROM windows, bank-switched with ports `0xC0-0xC3` (`0xC2`: window at `0x20000`, `0xC3`: `0x30000`, `0xC0`: the linear area from `0x40000`, `0xC1`: the SRAM window at `0x10000`); the ROM's last 16 bytes (at `0xFFFF0`) hold the reset vector and header |
| I/O | Byte-wide ports (`WsPort`): `0x00` DISPCTRL, `0x02` line counter, `0x04` sprite table base, `0x1C-0x1F` palette colors, `0x40-0x52` DMA, `0xA0` hardware type, `0xB0` interrupt vector base, `0xB2` enable, `0xB4` status, `0xB6` acknowledge, `0xB5` keypad |

Reset vector: `FFFF:0000` = physical `0xFFFF0` (a far jump into the ROM).

## Which memory type to use

`WsWorkRam` (internal RAM, 16 KB/64 KB) for variable hunting, `WsPrgRom` (cartridge ROM scans), `WsCartRam`, `WsInternalEeprom`, `WsPort` (I/O space), `WsMemory` (CPU view).

## Notes

- `get_cpu_state`: `PC, SP, F, AX, BX, CX, DX, AL.., CS, DS, ES, SS, SI, DI, BP, IP`. Addresses in `evaluate`/breakpoints are physical 20-bit addresses; use `CS*16+IP` for the current instruction.
- Buttons for `set_input`: read `mesen://buttons` for the exact mapping. The hardware has two d-pads (X1-X4 and Y1-Y4) plus A, B and Start; games held vertically use the other pad.
- Interrupts: vertical blank / HBlank timer / line compare / key press are raised through the interrupt controller at ports `0xB0-0xB6`.

## Generated facts

<!-- BEGIN GENERATED (docs/agents/tools/Generate-AgentDocs.ps1) - do not edit between the markers -->

Console id in MCP: `Ws`. CPUs: `Ws`.

### Memory types

Sizes are for a typical cartridge; ROM / save RAM sizes vary per game. Pass the name as `type` to read_memory / write_memory / memory_search_start / search_bytes (the Lua enum name is the same with a lowercase first letter).

| Type | Size (bytes) |
|---|---|
| `WsMemory` | 1048576 |
| `WsPrgRom` | 2097152 |
| `WsWorkRam` | 16384 |
| `WsCartRam` | 32768 |
| `WsInternalEeprom` | 128 |
| `WsPort` | 65536 |

### CPU registers (get_cpu_state)

- `Ws`: `PC`, `SP`, `F`, `AX`, `BX`, `CX`, `DX`, `AL`, `BL`, `CL`, `DL`, `AH`, `BH`, `CH`, `DH`, `CS`, `DS`, `ES`, `SS`, `SI`, `DI`, `BP`, `IP`

### emu.getState() keys

Flat table with dotted keys (`emu.getState()["ppu.scanline"]`); `setState` takes the same keys. Cartridge hardware adds or removes keys.

- `(top level)`: clockRate (number), consoleType (string), fps (number), frameCount (number), masterClock (number), region (string), verticalMode (boolean)
- `apu.*`: forceOutput2 (boolean), forceOutput4 (boolean), forceOutputCh2Voice (boolean), headphoneEnabled (boolean), holdChannels (boolean), internalMasterVolume (number), masterVolume (number), soundTest (number), speakerEnabled (boolean), speakerVolume (number), waveTableAddress (number)
- `apu.ch1.*`: enabled (boolean), frequency (number), leftOutput (number), leftVolume (number), rightOutput (number), rightVolume (number), samplePosition (number), timer (number)
- `apu.ch2.*`: enabled (boolean), frequency (number), halfPcmVolumeLeft (boolean), halfPcmVolumeRight (boolean), leftOutput (number), leftVolume (number), maxPcmVolumeLeft (boolean), maxPcmVolumeRight (boolean), pcmEnabled (boolean), rightOutput (number), rightVolume (number), samplePosition (number), timer (number)
- `apu.ch3.*`: enabled (boolean), frequency (number), leftOutput (number), leftVolume (number), rightOutput (number), rightVolume (number), samplePosition (number), sweepEnabled (boolean), sweepPeriod (number), sweepScaler (number), sweepTimer (number), sweepValue (number), timer (number), useSweepCpuClock (boolean)
- `apu.ch4.*`: enabled (boolean), frequency (number), holdLfsr (number), leftOutput (number), leftVolume (number), lfsr (number), lfsrEnabled (boolean), noiseEnabled (boolean), rightOutput (number), rightVolume (number), samplePosition (number), tapMode (number), tapShift (number), timer (number)
- `apu.filterL.*`: a0 (number), b1 (number), prevSample (number)
- `apu.filterR.*`: a0 (number), b1 (number), prevSample (number)
- `apu.voice.*`: controlHigh (number), controlLow (number), divisor (number), enabled (boolean), input (number), leftOutput (number), leftSample (number), rightOutput (number), rightSample (number), shift (number), timer (number), updateRightValue (boolean)
- `cart.*`: selectedBanks0 (number), selectedBanks1 (number), selectedBanks2 (number), selectedBanks3 (number)
- `controlManager.*`: inputSelect (number), needKeyIrq (boolean), pollCounter (number), prevInput (number), soundButtonPressed (boolean)
- `controlManager.controlDevices[0].*`: strobe (boolean)
- `controlManager.controlDevices[1].*`: strobe (boolean)
- `cpu.*`: ax (number), bp (number), bx (number), cs (number), cx (number), cycleCount (number), di (number), ds (number), dx (number), es (number), halted (boolean), ip (number), mulOverflow (boolean), mulOverflow16 (boolean), opCode (number), powerOff (boolean), si (number), sp (number), ss (number), suppressIrqClock (number), suppressTrapClock (number)
- `cpu.flags.*`: auxCarry (boolean), carry (boolean), direction (boolean), irq (boolean), mode (boolean), overflow (boolean), parity (boolean), sign (boolean), trap (boolean), zero (boolean)
- `cpu.modRm.*`: mode (number), offset (number), register (number), rm (number), segment (number)
- `cpu.prefetch.*`: data0 (number), data1 (number), data10 (number), data11 (number), data12 (number), data13 (number), data14 (number), data15 (number), data2 (number), data3 (number), data4 (number), data5 (number), data6 (number), data7 (number), data8 (number), data9 (number), fetchCs (number), fetchIp (number), readPos (number), size (number), waitCycles (number), writePos (number)
- `cpu.prefix.*`: lock (boolean), prefixCount (number), preserve (boolean)
- `dmaController.*`: gdmaControl (number), gdmaDest (number), gdmaLength (number), gdmaSrc (number), sdmaControl (number), sdmaDecrement (boolean), sdmaEnabled (boolean), sdmaFrequency (number), sdmaHold (boolean), sdmaHyperVoice (boolean), sdmaLength (number), sdmaLengthReloadValue (number), sdmaRepeat (boolean), sdmaSrc (number), sdmaSrcReloadValue (number), sdmaTimer (number)
- `internalEeprom.*`: cmdStartClock (number), command (number), control (number), idle (boolean), internalEepromWriteProtected (boolean), readBuffer (number), readDone (boolean), writeBuffer (number), writeDisabled (boolean)
- `memoryManager.*`: activeIrqs (number), bootRomDisabled (boolean), cartWordBus (boolean), colorEnabled (boolean), enable4bpp (boolean), enable4bppPacked (boolean), enableLowBatteryNmi (boolean), enabledIrqs (number), irqVectorOffset (number), powerOffRequested (boolean), slowPort (boolean), slowRom (boolean), slowSram (boolean), systemControl2 (number), systemTest (number)
- `ppu.*`: backPorchScanline (number), bgColor (number), bwPalettes0 (number), bwPalettes1 (number), bwPalettes10 (number), bwPalettes11 (number), bwPalettes12 (number), bwPalettes13 (number), bwPalettes14 (number), bwPalettes15 (number), bwPalettes16 (number), bwPalettes17 (number), bwPalettes18 (number), bwPalettes19 (number), bwPalettes2 (number), bwPalettes20 (number), bwPalettes21 (number), bwPalettes22 (number), bwPalettes23 (number), bwPalettes24 (number), bwPalettes25 (number), bwPalettes26 (number), bwPalettes27 (number), bwPalettes28 (number), bwPalettes29 (number), bwPalettes3 (number), bwPalettes30 (number), bwPalettes31 (number), bwPalettes32 (number), bwPalettes33 (number), bwPalettes34 (number), bwPalettes35 (number), bwPalettes36 (number), bwPalettes37 (number), bwPalettes38 (number), bwPalettes39 (number), bwPalettes4 (number), bwPalettes40 (number), bwPalettes41 (number), bwPalettes42 (number), bwPalettes43 (number), bwPalettes44 (number), bwPalettes45 (number), bwPalettes46 (number), bwPalettes47 (number), bwPalettes48 (number), bwPalettes49 (number), bwPalettes5 (number), bwPalettes50 (number), bwPalettes51 (number), bwPalettes52 (number), bwPalettes53 (number), bwPalettes54 (number), bwPalettes55 (number), bwPalettes56 (number), bwPalettes57 (number), bwPalettes58 (number), bwPalettes59 (number), bwPalettes6 (number), bwPalettes60 (number), bwPalettes61 (number), bwPalettes62 (number), bwPalettes63 (number), bwPalettes7 (number), bwPalettes8 (number), bwPalettes9 (number), bwShades0 (number), bwShades1 (number), bwShades2 (number), bwShades3 (number), bwShades4 (number), bwShades5 (number), bwShades6 (number), bwShades7 (number), control (number), cycle (number), drawOutsideBgWindow (boolean), drawOutsideBgWindowLatch (boolean), firstSpriteIndex (number), frameCount (number), highContrast (boolean), irqScanline (number), lastScanline (number), lcdControl (number), lcdEnabled (boolean), lcdTftConfig0 (number), lcdTftConfig1 (number), lcdTftConfig2 (number), lcdTftConfig3 (number), lcdTftConfig4 (number), lcdTftConfig5 (number), lcdTftConfig6 (number), lcdTftConfig7 (number), scanline (number), screenAddress (number), showVolumeIconFrame (number), sleepEnabled (boolean), spriteCount (number), spriteCountLatch (number), spriteTableAddress (number), spritesEnabled (boolean), spritesEnabledLatch (boolean)
- `ppu.bgLayers[0].*`: enabled (boolean), enabledLatch (boolean), mapAddress (number), mapAddressLatch (number), scrollX (number), scrollXLatch (number), scrollY (number), scrollYLatch (number)
- `ppu.bgLayers[1].*`: enabled (boolean), enabledLatch (boolean), mapAddress (number), mapAddressLatch (number), scrollX (number), scrollXLatch (number), scrollY (number), scrollYLatch (number)
- `ppu.bgWindow.*`: bottom (number), bottomLatch (number), enabled (boolean), enabledLatch (boolean), left (number), leftLatch (number), right (number), rightLatch (number), top (number), topLatch (number)
- `ppu.icons.*`: aux1 (boolean), aux2 (boolean), aux3 (boolean), horizontal (boolean), sleep (boolean), value (number), vertical (boolean)
- `ppu.spriteWindow.*`: bottom (number), bottomLatch (number), enabled (boolean), enabledLatch (boolean), left (number), leftLatch (number), right (number), rightLatch (number), top (number), topLatch (number)
- `serial.*`: enabled (boolean), hasReceiveData (boolean), hasSendData (boolean), highSpeed (boolean), receiveBuffer (number), receiveOverflow (boolean), sendBuffer (number), sendClock (number)
- `timer.*`: control (number), hblankAutoReload (boolean), hblankEnabled (boolean), hreloadValue (number), htimer (number), vblankAutoReload (boolean), vblankEnabled (boolean), vreloadValue (number), vtimer (number)

<!-- END GENERATED -->
