# FC-LINK: a link cable between two Famicoms

FC-LINK is a cable between the expansion ports of two Famicoms. MesenCE emulates both consoles in one process. NES/Famicom only
(iNES and UNIF games); both consoles run the same ROM.

## Using it through MCP

| Step | Call |
|---|---|
| Connect | `load_rom {path, fc_link: "two_consoles"}` (or `"loopback"`: one console with a plug that wires its outputs to its inputs) |
| Start delay, roles | `fc_link_offset` (CPU cycles the second console is powered on later), `fc_link_master: 2` (the plug with the role strap is in console 2) |
| See the lines | `get_link_status {trace: 40}`: roles, OUT1/OUT2, the `$4017` bits each console sees, cycle, PC, and the latest edges of both consoles in time order |
| Second console's RAM | `read_memory {type: "NesMemory", address, length, console: 2}` (also `NesInternalRam`) |
| Players | `set_input` port 0 = console 1, port 1 = console 2 (its own controller port 1) |
| Disconnect | `load_rom {path, fc_link: "off"}` |

The `fc_link*` settings stay in effect for later `load_rom` calls (they are emulator settings, also in the NES settings window).
The screenshot shows both screens side by side (console 1 left). `get_screen_hash` covers both screens. Movies and save states
remember the cable; a state of two consoles cannot be loaded into one, and the other way round. Battery memory of console 2 is
saved separately (`game.p2.sav`).

**Debugging the slave side:** breakpoints, stepping, trace and labels work on console 1 only. Load with `fc_link_master: 2` to run
the slave code on console 1. A reset resets both consoles.

## Wiring

| Signal | Sent with | Read by the partner |
|---|---|---|
| CLK (master) / ACK (slave) | `$4016` bit 1 (OUT1) | `$4017` bit 1 |
| DATA | `$4016` bit 2 (OUT2) | `$4017` bit 2 |
| Role strap | master's plug ties /D3 to ground | `$4017` bit 3 = 1 on the master |

Inputs are inverted: a line driven high reads 0; an unconnected input reads 0.

| `$4017 & $0E` | Meaning |
|---|---|
| bit 3 set | this console is the master |
| `x11x` (bits 2, 1 set) | the partner is there and idle (both its outputs low) |
| `000x` | no cable (or, for the slave, the master holds CLK and DATA high) |

## Protocol (v1, implemented in `Tests/Mcp/FcLink/fc_link.s`)

One byte is exchanged in both directions at once, most significant bit first, four phases per bit:

1. The master sets DATA, then raises CLK with a separate write.
2. The slave sees CLK = 1, reads DATA, sets its own DATA, then raises ACK with a separate write.
3. The master sees ACK = 1, reads DATA, lowers CLK.
4. The slave sees CLK = 0 and lowers ACK; the master waits for ACK = 0.

- A byte ends with both lines low on both sides (idle).
- Handshake: the master sends `$A5` while the slave sends `$5A`. A master that receives `$A5` back is talking to a loopback plug.
- The slave only starts after it has seen the partner idle: without a cable it would see CLK = 1 forever.
- Timeouts: every wait gives up after about a frame and releases both lines. After an error the master keeps the lines idle for
  at least two frames, then shakes hands again.
- OUT0 (joypad strobe) shares `$4016`: keep a shadow of bits 1-2 (`fcl_out`) and merge it into every write, and change only one
  cable line per write. Reading the joypads in the NMI is then safe during a transfer.

`fc_link.s` is a small ca65 library (`fcl_init`, `fcl_detect`, `fcl_wait_idle`, `fcl_master_exchange`, `fcl_slave_exchange`) that a
game can include; `link_test.s` next to it shows a complete program. Its RAM results are listed at the top of that file.

## What the emulation does not check

Voltages, edge shapes, power and ground between two real consoles. Test the wiring on hardware.
The two clocks are identical (no crystal drift). A read right after an OAM or DMC DMA can see a level that is a few hundred
cycles old; a protocol with acknowledgements only waits longer because of it.
