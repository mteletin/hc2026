; ===========================================================================
; v2.calls.inc -- system v2's shared numbering: its calls, its pages, the
;                 watch's page and statuses, the CONOUT hook's addresses
;
; What it is:  what every system built on v2's sources agrees on, whatever
;              sits where in its own memory: CP/M 2.9 (v2.layout.inc, which
;              includes this) and CP/M 3.9 (hc2000-cpm39, which includes only
;              this). The pipe's pages and their format, the BDOS calls 112
;              to 121, the process table's page, the paged store's named
;              ranges, the frame interrupt's page for a watched command and
;              its statuses, and where the BIOS's CONOUT hook and its vector
;              are.
; Builds:      no bytes of its own (EQUs only).
; Provenance:  house code (hc2000-emu), moved here from v2.layout.inc.
; ===========================================================================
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
; PipeFunction, the stub's control call (E = what, D = a byte), is each
; image's own: CP/M 2.9 uses 112 (v2.layout.inc); CP/M 3.9 uses 122, because
; 112 is CP/M 3's List Block, which stays DRI's BDOS's (cpm39.layout.inc).
NoteInFunction  EQU 113           ; the shell's note: 128 bytes from DE, kept across warm boots
NoteOutFunction EQU 114           ; the note back to DE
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
;   1024-1279   the level store: the world card's pages in it while it holds
;               it (WorldAssetPage, WorldPoolPage)
;   4000h up    a running program's own while it runs (HCASM's and FM5's
;               below). Nothing reserves these: they are plain paged RAM the
;               main maps. Two programs' ranges may share pages (FM5's copy
;               store and HCASM's symbols both start at 4000h) only because
;               one program runs at a time and neither keeps them past its
;               end; one program's own ranges never share a page, and none
;               of them meets the system's or the machine's.
; The 3D engine's level store (1024-1279; ExpansionArena's store), which a
; program fills with STORE WRITE and its units show: one program's at a time.
; The world card (hc2000-open-world) writes its own pages there only while it
; holds the store: a world command takes it (WORLD's INIT_ASSETS, HOST, JOIN);
; LEAVE, a reset, and any other program's STORE WRITE or STORE GATHER give it
; up, and its session ends with it. Its pages: store pages 0-2 (the directory,
; the colormap, the sky) and the pool its chunks stream into (store pages
; 16-207). PagedStoreLayoutTests holds the card's numbers to these.
LevelStorePage  EQU 1024
LevelStorePages EQU 256
WorldAssetPage  EQU LevelStorePage
WorldAssetPages EQU 3
WorldPoolPage   EQU LevelStorePage+16
WorldPoolPages  EQU 192
X3SamplePage    EQU 896
X3SamplePages   EQU 64
ProcPages       EQU 17            ; the table and one output page per side Z80
HcasmSymPage    EQU 0x4000        ; HCASM: the symbols, HcasmPages pages
HcasmOutPage    EQU 0x4010        ; HCASM: the program it writes
HcasmMapPage    EQU 0x4020        ; HCASM: its copy of the library's NAMES.TXT
HcasmPages      EQU 4
; FM5 and READ (Turbo Pascal, software/fm and software/read) cannot include
; this file: their sources have the same numbers (FM5A.PAS: pmove's 16384,
; dirpage, idxpage; FM5B.PAS: the copy's cap; READA.PAS: linepage), and
; PagedStoreLayoutTests holds them together.
Fm5CopyPage     EQU 0x4000        ; FM5: the copy store, a file read whole, 128 records a page
Fm5CopyPages    EQU 251           ; 32000 records and a last read's 15 more
Fm5DirPage      EQU 0x4200        ; FM5: each panel's directory, one page each
Fm5DirPages     EQU 2
Fm5IdxPage      EQU 0x4202        ; FM5: each panel's order, and the selection
Fm5IdxPages     EQU 1
; READ (Turbo Pascal, software/read) likewise: READA.PAS's linepage.
ReadLinePage    EQU 0x4203        ; READ: each display line's offset, column, flags and code mark
ReadLinePages   EQU 1
; WEB (src-library/applications/web) on a machine with paged RAM: its element,
; image, history and link tables (web.asm's WebTab*, 9 KiB of the page).
WebTabPage      EQU 0x4204
WebTabPages     EQU 1

; The BIOS's CONOUT goes through the stub's hook while CP/M 2.9 runs: the boot
; hook points the jump at 0xD30C there, and the hook goes on to the vector.
StubConHookAt   EQU 0xD2CC        ; the hook's entry
StubConVectorAt EQU 0xD2FE        ; the word the boot hook writes: where CONOUT goes on
; A command run for a program (118) may have a time limit (hc2000-machine-
; agent): while it runs, I = WatchPage, so the frame interrupt's IM 2 vector
; is the stub's word at WatchPage*256+FFh, which points at the folder
; resident's WatchHandler; it counts the limit down in frames and stops the
; command at its end. Its data and the handler sit where each system puts
; them (CP/M 2.9: v2.layout.inc's WatchDataAt).
WatchPage       EQU 0xD0
WatchSystemPage EQU 0xFE          ; I as the BIOS sets it
WatchClassAt    EQU WatchPage*256+0x101 ; the stub's StubWatchClass, right after the vector
WatchTimedOut   EQU 0xFE          ; the status of a command stopped at its limit
WatchNoInput    EQU 0xFD          ; ... stopped while waiting for the keyboard
