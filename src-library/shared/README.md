# Shared libraries and targets

The routines and facts the library's programs share, kept once (decision
`hc2000-asm-library-build-v1`). A program INCLUDEs them by name; a build for a
target puts this folder and the target's `targets.inc` on the search path.

## Building

```
hc build --target hc2000-v1        # every program that declares the original HC2000
hc build --target hc2000-v2        # every program that declares the extended HC2000 on CP/M 2.2
hc build --target hc2000-v2 --only extended --out build/
hc asm src-library/extended/tools/mfmt/mfmt.asm -o MFMT.COM --target hc2000-v2
hc build --facts hc2000-v2         # print a target's targets.inc
hc world house.world -o HOUSE.W3D  # a 3D engine world (e3d) from its text
hc asm ~/hc2000/B/u0/HELLO.ASM -o ~/hc2000/B/u0/HELLO.COM --target hc2000-v2
```

`hc` carries a copy of this folder (`<hc's folder>/src-library/shared`), so a program
written anywhere builds for a target: `hc asm --target` uses `--library <src-library>`
when given, else the library the source sits in, else the copy installed with `hc`.

`hc build` reads the category manifests (`../<category>/manifest.json`) as its
recipes and builds each program that declares the target. It prints one line per
program, and skips a program that does not declare the target. It stops at the
first failure with the assembler's diagnostics, and checks every program against
its pinned sha256. `cpm3` is declared and builds nothing until CP/M 3 lands.

| target | manifest name | `TARGET` | what it is |
|---|---|---|---|
| `hc2000-v1` | `original` | 1 | the original HC2000: the faithful ROM and CP/M 2.2 as it ships |
| `hc2000-v2` | `extended-cpm22` | 2 | the extended HC2000 under CP/M 2.2 |
| `cpm3` | `cpm3` | 3 | the extended HC2000 under CP/M 3.0 (declared) |

`--target` defines `TARGET` (the number) and `TARGET_<NAME>` (1), for example
`TARGET_HC2000_V2`. Prefer the facts in `targets.inc` to `IF TARGET = n` ladders.

## The libraries

Each library lives at `<lib>/<version>/<lib>.inc`. `<lib>/<lib>.inc` includes the
current version. A program floats with `INCLUDE "bdos/bdos.inc"` or pins with
`INCLUDE "bdos/1/bdos.inc"`. Each version asserts its own number on its first line.

| library | what it holds | needs first |
|---|---|---|
| `targets/<target>/targets.inc` | generated machine facts: `BIOS_BASE`, `BDOS_ENTRY`, the identity bank's ports and capability bits, `TARGET_ID` | nothing |
| `bdos/1` | the page zero layout (`BDOS`, `CPM_FCB`, `CPM_TAIL` ...), the BDOS function names (`C_WRITESTR`, `F_OPEN` ...), the FCB layout | nothing |
| `console/1` | `CHAR_CR`, `CHAR_LF`, `CHAR_EOS`; `CONSOLE_PRINT_CODE name` (print to '$'); `CONSOLE_CRLF_TEXT name` | `bdos` |
| `disk/1` | the BIOS jump-table entries (`BIOS_SELDSK` ...), drive numbers, the DPH and DPB layouts | `targets.inc` |
| `machineid/1` | the identity bank reader (`MACHINEID_PROBE`, `MACHINEID_READ`, `MACHINEID_CODE`) | nothing |
| `clock/1` | deadlines timed by a clock, never by counting: the X3's master clock, else the frame interrupt (`clock_set`, `clock_passed`, `clock_pause`, `clock_look`; `CLOCK_CODE` once); D:/docs/dev/TIMING.HCD | nothing |
| `rowwait/1` | HALT-based wait for expansion row interrupts at 7F9Dh (unit done, mailbox wait, DMA complete, X2 card free), chaining 50 Hz ticks with automatic polling fallback (`rowwait_begin`, `rowwait_sleep`, `rowwait_end`; `ROWWAIT_CODE` or `ROWWAIT_CODE_AT` once); D:/docs/dev/X0.HCD | nothing |
| `e3d/1` | the 3D engine for the full workstation: rooms joined by doors drawn by the compute units and shown on the X2 (`e3d_init`, `e3d_frame`, `e3d_leave`, the camera calls; `E3D_CODE` once); its worlds come from `hc world`; D:/docs/game/ENGINE3D.HCD | `targets.inc` |
| `gamelink/1` | lockstep multiplayer over the expansion row's game link (`gl_probe`, `gl_mode`, `gl_join`, `gl_step`, `gl_leave`, lobby messages and address helpers; `GAMELINK_CODE` once); online by default; D:/docs/game/GAMEKIT.HCD | nothing |

`targets.inc` is generated (`hc build --facts`) from the records the running
machine answers with. A test fails when a checked-in copy and the generator differ,
and the SYSINFO guest tests check `BIOS_BASE` and `BDOS_ENTRY` against what the
booted machine has in page zero.
