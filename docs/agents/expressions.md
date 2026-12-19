# Debugger expressions

The same expression language is used by the `evaluate` tool, breakpoint conditions (`set_breakpoint {condition}`), conditional tracing
(`trace_start {condition}`), the trace log format and the GUI debugger's watch/condition boxes. Expressions are evaluated against a
CPU (`cpu` argument; default: the main CPU), so register names depend on the CPU - see [reference/expression-tokens.md](reference/expression-tokens.md).

```
evaluate {"expression": "[$0075] + 1"}
set_breakpoint {"address": "$C020", "type": "x", "condition": "A == $10 && [$00] > 2"}
```

`evaluate` returns `{value, hex, result_type}`; `result_type` is `Numeric`, `Boolean` (comparison / logical result) or `Invalid` (syntax error,
unknown name, label out of scope - the value is then 0). A breakpoint condition passes when the result is non-zero.
Evaluation is lenient: a dangling operator (`1 +`) may still produce a value, so check `result_type` when you test an expression.

## Numbers

| Form | Example | Notes |
|---|---|---|
| Decimal | `255` | |
| Hex | `$FF`, `0xFF` | case-insensitive |
| Binary | `%1011` | only where a value is expected (at the start or after an operator); `10 % 5` is modulo |

## Operators (highest precedence first)

| Precedence | Operators | Notes |
|---|---|---|
| 11 | unary `+ - ~ !` and `:` `#` | `~` bitwise not, `!` logical not |
| 10 | `* / %` | integer division |
| 9 | `+ -` | |
| 8 | `<< >>` | |
| 7 | `< <= > >=` | |
| 6 | `== !=` | |
| 5 | `&` | bitwise and - **lower than `==`**, so write `(x & $80) == $80` |
| 4 | `^` | xor |
| 3 | `|` | |
| 2 | `&&` | logical and |
| 1 | `\|\|` | logical or |

Parentheses `( )` group. When in doubt, add parentheses.

## Reading memory

| Syntax | Meaning |
|---|---|
| `[addr]` | read one byte at a CPU address (`[$2002]`, `[$0000 + X]`, `[[$10]]` = indirect through a zero-page byte value) |
| `{addr}` | read a 16-bit little-endian word |
| `#addr` | read a 32-bit little-endian value (`#$FFFA`, `#($4500+1)`) |
| `:addr` | the **absolute address** (offset in the underlying ROM/RAM that the CPU address maps to); `-1` when the address is not backed by ROM/RAM. Use it to compare bank-independent positions |

Reads happen on the CPU's address space without side effects. Labels work inside the brackets: `[player_x]`.

## Labels and names

- A bare label (`player_x`) evaluates to its **CPU address**; `[player_x]` reads the byte stored there. Label names: letters, digits, `_`, `@`; they must exist (`set_label`, `import_labels`) - an unknown name makes the result `Invalid`.
- Register / status names are the tokens of the current CPU: `A X Y PS SP PC` (6502 family), `AF BC DE HL` (Z80 / Game Boy), `R0-R15 CPSR` (ARM), ... plus PPU/system values such as `scanline`, `cycle`, `frame` (NES/SNES/...), and flags such as `pscarry`, `psnegative`.
- Tokens that exist on every CPU and only make sense inside a memory-access breakpoint condition: `value` (the byte being read/written), `address` (CPU address accessed), `memaddress` (absolute address), `iswrite`, `isread`, `isdma`, `isdummy` (dummy read/write cycles), `oppc` (address of the instruction that did the access).

## Examples

| Goal | Expression |
|---|---|
| Stop when A equals 16 | `A == $10` |
| Only in vblank (NES) | `scanline >= 241` |
| Write of `$05` to `$0075` | `address == $75 && iswrite && value == 5` (set the breakpoint with type `w` on that address) |
| Write that makes a counter drop below 3 | `iswrite && value < 3` |
| Bit 7 of a status byte set | `([$2002] & $80) != 0` |
| Only executions from one bank (bank-independent) | `:PC >= $4000 && :PC < $8000` |
| 16-bit position | `{player_x} > 120` |
| Compare with another byte | `[$0300 + X] == [$0075]` |
| Trace only the main-ROM area | `trace_start {"condition": "PC >= $8000"}` |

## Trace log format

`trace_start {"format": "..."}` uses `[Expression,Width h]` placeholders: `[PC,4h]` (4 hex digits), `[A,2h]`, `[X]`, `[Disassembly]`,
`[Cycle]`, ... e.g. `"[PC,4h] [Disassembly] A:[A,2h] X:[X,2h]"`.

## Pitfalls

- `&`, `^` and `|` bind **looser than** comparison operators (as in C): `A & 1 == 1` means `A & (1 == 1)`. Parenthesize bit tests.
- Booleans are 1/0 numbers when used in arithmetic.
- 16-bit work on 8-bit CPUs is explicit: `{$10}` for a word, or `[$10] | ([$11] << 8)`.
- On banked systems a CPU address is ambiguous; combine it with `:` or set the breakpoint on the raw ROM address with `set_label`/`convertAddress` knowledge.
