; ===========================================================================
; cpm39.layout.inc -- where CP/M 3.9's own parts are (hc2000-cpm39)
;
; What it is:  CP/M 3.9 is the nonbanked CP/M 3.1 system in its 3.9 layout
;              (cpm3.layout.inc with CPM39 = 1) plus CP/M 2.9's additions:
;              a common stub between DRI's BDOS and the BIOS (cpm39.sys.asm)
;              and a page of paged RAM with 2.9's calls (115-121), which the
;              cold start fills from the image. The pipe's pages, the call
;              numbers and the time limit's interrupt page are 2.9's
;              (src-library/extended/bios-upgrade/v2/v2.calls.inc, which this
;              includes), so the 2.9 sources the page and the shell include
;              mean the same here.
; Builds:      no bytes of its own; included by cpm39.sys.asm and the cold
;              start.
; Provenance:  house code (hc2000-emu).
; ===========================================================================

; The common stub: from the BDOS's end (BdosLoad + 20E7h) to the BIOS, and the
; BIOS's own room above its end (cpm3.bios.asm, Cpm39StubBase) to the BOOT
; block. The BDOS's entry in page zero (the system block's and the tape area's
; jump) goes to StubEntry first.
StubLowBase     EQU BdosLoad+0x20E8   ; CEE8: the BDOS image ends at CEE6
StubLowLimit    EQU 0xD300
StubHighLimit   EQU 0xD9C0

; The folder shell's map (16 folders of 16 bytes) and search path (8 drives),
; in the stub, where the FOLD header at (0006) names them for the folder tools.
FolderMapAt     EQU 0xCF70
FolderPathAt    EQU FolderMapAt+256

; The page: 2.9's calls run from it in the window, as in 2.9's BDOS page.
BdosPage        EQU 882
BdosPageBase    EQU 0x8000
BdosExtrasAt    EQU 0x8100        ; call 115 (bdos.extras.inc)
BdosExtrasLimit EQU BdosExtrasAt+0x400
Cpm29At         EQU BdosExtrasLimit
Cpm29Limit      EQU Cpm29At+0x800
X4At            EQU Cpm29Limit
X4Limit         EQU X4At+0x800
PageRecords     EQU (X4Limit-BdosPageBase)/128

; CP/M 2.9's numbering, shared: the pipe's pages, the calls 113-121, the
; process table, the paged store's named ranges, the time limit's interrupt
; page, the CONOUT hook's addresses.
INCLUDE "../../../../src-library/extended/bios-upgrade/v2/v2.calls.inc"
; The pipe's control call: 122 (2.9's 112 is CP/M 3's List Block, which stays
; DRI's BDOS's).
PipeFunction    EQU 122

; Call 115 reads the caller's DMA address: CP/M 3 keeps it in the SCB, @CRDMA.
BdosDmaAt       EQU ScbAt+0x3C

; Where call 121 puts the X4 card's glue (x4load.inc): as on 2.9, 280h and 200h
; under the BDOS's entry page, here the TPA's top (A400, the tape area).
X4GlueLimit     EQU TapeArea
X4TpAt          EQU X4GlueLimit-0x280
X4MbAt          EQU X4GlueLimit-0x200

; The version 116 answers and VER's words (cpm29.inc, bdos.extras.inc).
SystemVersion   EQU 0x39
SystemVersionWords MACRO
    DB "CP/M 3.9 (3.1 COMPATIBLE)",13,10
    DB "PIPES, REDIRECTION, COMMAND LISTS, RUN AND COME BACK",13,10,'$'
ENDM
