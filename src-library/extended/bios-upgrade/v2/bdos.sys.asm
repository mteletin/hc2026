; ===========================================================================
; bdos.sys.asm -- BDOS.SYS: the paged BDOS of system v2 (hc2000-v2-system)
;
; What it is:  the full workstation's BDOS as a file on C:, loaded at the first
;              boot into page BdosPage and run from the window behind the
;              common stub (bdos.stub.inc): the supplied CP/M 2.2 BDOS
;              (bdos.core.inc) built with BdosPaged, then the stub's image,
;              then the calls run from the page as the BDOS is (115, the X2
;              VGA console's mode, bdos.extras.inc; 116-119, CP/M 2.9's,
;              cpm29.inc; 121, X4's glue, x4load.inc), then the fast
;              sequential read (bdos.fast.inc). SystemVersion and
;              SystemVersionWords below say which system the image is; CP/M
;              3.9's image (hc2000-cpm39) includes the same files with its
;              own.
; Builds:      BDOS.SYS on the workstation's C:, the page image from 0x8000.
; Runs on:     hc2000-v2-full-workstation-v1, loaded by its boot hook.
; Provenance:  house code (hc2000-emu) around the supplied BDOS.
; ===========================================================================
INCLUDE "v2.layout.inc"
INCLUDE "../workstation/ws.layout.inc"   ; the hard disks' port and the switch's state, for the fast read
BdosPaged EQU 1
; The system this image is: call 116's version (cpm29.inc) and VER's words
; (bdos.extras.inc). CP/M 3.9's image sets its own.
SystemVersion EQU 0x29
BdosDmaAt EQU BdosBase+0x0DAB      ; where the BDOS keeps the DMA's address
SystemVersionWords MACRO
    DB "CP/M 2.9, COMPATIBLE WITH CP/M 2.2",13,10
    DB "PIPES, REDIRECTION, COMMAND LISTS, RUN AND COME BACK",13,10,'$'
ENDM
ORG BdosPageBase
    DB "BDOS2",BdosVersion
ASSERT $ == BdosBase
INCLUDE "bdos.core.inc"
ASSERT $ <= StubImageAt
    DEFS StubImageAt-$,0
StubPagedBdos EQU 1                ; the paged BDOS's own part of the stub too
PHASE StubBase
INCLUDE "bdos.stub.inc"
DEPHASE
ASSERT StubEnd <= StubLimit
    DEFS BdosExtrasAt-$,0
INCLUDE "bdos.extras.inc"
ASSERT $ <= BdosExtrasLimit
    DEFS BdosExtrasLimit-$,0
INCLUDE "cpm29.inc"
ASSERT $ <= Cpm29Limit
    DEFS Cpm29Limit-$,0
INCLUDE "x4load.inc"
ASSERT $ <= X4Limit
    DEFS X4Limit-$,0
INCLUDE "bdos.fast.inc"
ASSERT $ <= FastLimit
    DEFS FastLimit-$,0
ASSERT (FastSectorAt & 0x1FF) == 0
ASSERT FastSectorLimit <= 0xBD00
