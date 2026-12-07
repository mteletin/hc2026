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
; Interface:   v2.calls.inc, included here, is the numbering CP/M 3.9 shares;
;              this file is CP/M 2.9's placement: the BDOS's page and its
;              parts, where the stub runs, X4's glue, the watch's data in the
;              folder resident.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
INCLUDE "v2.calls.inc"
PipeFunction    EQU 112           ; the stub's control call (E = what, D = a byte); CP/M 3.9's is 122 (v2.calls.inc)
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
FastAt          EQU X4Limit                         ; the fast sequential read (bdos.fast.inc, hc2000-3d-real-time)
FastLimit       EQU FastAt+0x400
BdosSysRecords  EQU (FastLimit-BdosPageBase)/128
; The fast read's 512-byte sector, in BdosPage after the image: never loaded
; from BDOS.SYS, only read after the block port has filled it. Its records
; are found by offset, so it starts on a 512-byte boundary, and it stays
; below 0xBD00, where the supplied BDOS keeps a byte of its own in the page.
FastSectorAt    EQU FastLimit
FastSectorLimit EQU FastSectorAt+0x200

; Where call 121 puts X4's glue (x4load.inc): Turbo Pascal's above its
; runtime's end, MBASIC's as the new BDOS entry, both under the BDOS's entry.
X4TpAt          EQU 0xC780
X4MbAt          EQU 0xC800
X4GlueLimit     EQU 0xCA00

; A watched command's data (v2.calls.inc: the watch), lying before the folder
; resident's WatchHandler.
WatchDataAt     EQU 0xCCA1        ; in the folder resident, after FolderSubAt
WatchCountAt    EQU WatchDataAt   ; frames left (0: not watching)
WatchWaitAt     EQU WatchDataAt+2 ; frames past the limit spent in the system
WatchWhyAt      EQU WatchDataAt+3
WatchHandlerAt  EQU WatchDataAt+4
