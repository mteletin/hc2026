; ===========================================================================
; v2.layout.inc -- where system v2's paged BDOS lives (hc2000-v2-system)
;
; What it is:  the addresses BDOS.SYS (bdos.sys.asm), the full workstation's
;              boot hook and its shell agree on. BDOS.SYS is one 16 KiB page
;              image: "BDOS2" and a version at 0x8000, the BDOS from 0x8006 to
;              0x8DFF, the stub's image from 0x8E00. The stub runs at StubBase
;              in common memory, copied there at every boot; the folder shell's
;              resident part sits right below it, and the TPA ends below that.
; Builds:      no bytes of its own (EQUs only).
; Provenance:  house code (hc2000-emu).
; ===========================================================================
BdosPage        EQU 882           ; beside the workstation's 880 (state) and 881 (cache)
BdosPageBase    EQU 0x8000        ; the window
BdosBase        EQU 0x8006        ; the BDOS, after the 6-byte signature
BdosVersion     EQU 2           ; 2: CP/M 2.9 (hc2000-cpm-29), the job and its calls in the page
StubImageAt     EQU 0x8E00        ; the stub's image in the page
StubBase        EQU 0xCD00        ; where it runs, up to the BIOS
StubLimit       EQU 0xD300
BdosExtrasAt    EQU StubImageAt+StubLimit-StubBase   ; code run from the page after the stub's image (call 115)
BdosExtrasLimit EQU BdosExtrasAt+0x400
Cpm29At         EQU BdosExtrasLimit                 ; CP/M 2.9's calls and its job (cpm29.inc)
Cpm29Limit      EQU Cpm29At+0x800
X4At            EQU Cpm29Limit                      ; the X4 maths card's call 121 and its glue (x4load.inc)
X4Limit         EQU X4At+0x800
BdosSysRecords  EQU (X4Limit-BdosPageBase)/128

; The v2 shell's pipe buffers (redirection and pipes): two runs of four pages,
; PipePageFirst to PipePageFirst+3 and (CP/M 2.9, hc2000-cpm-29, so a stage
; of a pipeline is fed from one while it is captured into the other)
; PipePageSecond to PipePageSecond+3. Each run's first page starts with its
; length and position; the first run's also holds the header that survives
; warm boots (the stub keeps the mode and the buffers' roles in common memory
; too, re-read at every boot) and the shell's note. Data byte n of a run lives
; at offset n+PipeData of its four pages taken as one 64 KiB run.
PipePageFirst   EQU 876
PipePageSecond  EQU 883           ; free on the workstation's page map, reserved with 876-882
PipeMagic       EQU 0x8000        ; "P"
PipeModeAt      EQU 0x8001        ; bit 0 capture console output, bit 1 feed console input
PipeLengthAt    EQU 0x8002        ; bytes held (in each run)
PipePositionAt  EQU 0x8004        ; next byte fed (in each run)
PipeSelAt       EQU 0x8006        ; bit 0 the run that captures, bit 1 the run that feeds (0 first, 1 second)
PipeNote        EQU 0x8080        ; 128 bytes the shell keeps across a warm boot
PipeData        EQU 0x0100        ; data's offset in the run
PipeLimit       EQU 0xFE00        ; at most this many bytes
PipeFunction    EQU 112           ; the stub's control call (E = what, D = a byte); 113/114 the note (DE)
VideoFunction   EQU 115           ; the X2 VGA console's mode (E = 0-2 to set, 0xFF to ask)
; CP/M 2.9's calls (hc2000-cpm-29), run from the BDOS's page as 115 is:
VersionFunction EQU 116           ; A = 29h, H = the features
StatusFunction  EQU 117           ; E = the program's status (0 succeeded)
ComeBackFunction EQU 118          ; DE = a command line and the line to come back with
JobFunction     EQU 119           ; the shell's own: its line's commands one by one
ProcFunction    EQU 120           ; side processes: DE = the program's process dispatcher (0 none); HL = the table's page
LoadFunction    EQU 121           ; the shell's: a program is at 0100h, about to run (X4's glue, hc2000-x4-workstation)
ProcTablePage   EQU 960           ; the process table; the 16 output pages follow it (hc2000-side-processes)

; The paged store's pages (16 KiB each) that the system and the house's
; programs use, beside the machine's own map (decision hc2000-paged-store-map-v2:
; 0-511 the M: drive, 512-575 the side Z80s, 576-831 the tape, 832-863 the
; driver Z80s, 864 CP/NET, 865-874 the X2's screens, 1024-1279 the 3D engine's
; store). No two ranges share a page; PagedStoreLayoutTests checks these
; against the machine's reservations and the programs that use them.
;   876-886     the system's own: PipePageFirst, 880 state, 881 cache,
;               BdosPage, PipePageSecond (reserved at composition)
;   896-959     the X3's sample pages: programs fill them and the card plays
;               them (X3.HCD); nothing reserves them, so the card may DMA them
;   960-976     the side processes' table and output (ProcTablePage, reserved)
;   4000h up    a running program's own while it runs (HCASM's and FM5's
;               below). Nothing reserves these: they are plain paged RAM the
;               main maps. Two programs' ranges may share pages (FM5's copy
;               store and HCASM's symbols both start at 4000h) only because
;               one program runs at a time and neither keeps them past its
;               end; one program's own ranges never share a page, and none
;               of them meets the system's or the machine's.
X3SamplePage    EQU 896
X3SamplePages   EQU 64
ProcPages       EQU 17            ; the table and one output page per side Z80
HcasmSymPage    EQU 0x4000        ; HCASM: the symbols, HcasmPages pages
HcasmOutPage    EQU 0x4010        ; HCASM: the program it writes
HcasmMapPage    EQU 0x4020        ; HCASM: its copy of the library's NAMES.TXT
HcasmPages      EQU 4
; FM5 (Turbo Pascal, software/fm) cannot include this file: its source has the
; same numbers (FM5A.PAS: pmove's 16384, dirpage; FM5B.PAS: the copy's cap),
; and PagedStoreLayoutTests holds the two together.
Fm5CopyPage     EQU 0x4000        ; FM5: the copy store, a file read whole, 128 records a page
Fm5CopyPages    EQU 251           ; 32000 records and a last read's 15 more
Fm5DirPage      EQU 0x4200        ; FM5: each panel's directory, one page each
Fm5DirPages     EQU 2

; The BIOS's CONOUT goes through the stub's hook while CP/M 2.9 runs: the boot
; hook points the jump at 0xD30C there, and the hook goes on to the vector.
StubConHookAt   EQU 0xD2CC        ; the hook's entry
; A command run for a program (118) may have a time limit (hc2000-machine-
; agent): while it runs, I = WatchPage, so the frame interrupt's IM 2 vector
; is the stub's word at WatchPage*256+FFh, which points at the folder
; resident's WatchHandler; it counts the limit down in frames and stops the
; command at its end. The data lies before the handler.
WatchPage       EQU 0xD0
WatchSystemPage EQU 0xFE          ; I as the BIOS sets it
WatchDataAt     EQU 0xCCA1        ; in the folder resident, after FolderSubAt
WatchCountAt    EQU WatchDataAt   ; frames left (0: not watching)
WatchWaitAt     EQU WatchDataAt+2 ; frames past the limit spent in the system
WatchWhyAt      EQU WatchDataAt+3
WatchHandlerAt  EQU WatchDataAt+4
WatchClassAt    EQU WatchPage*256+0x101 ; the stub's StubWatchClass, right after the vector
WatchTimedOut   EQU 0xFE          ; the status of a command stopped at its limit
WatchNoInput    EQU 0xFD          ; ... stopped while waiting for the keyboard
StubConVectorAt EQU 0xD2FE        ; the word the boot hook writes: where CONOUT goes on
