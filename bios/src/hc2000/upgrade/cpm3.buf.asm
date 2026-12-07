; Nonbanked CP/M 3 system block. Load at A900h, directly below the BDOS at
; B200h, separate from the D300h BIOS (binding: hc2000-cpm3-bios doc
; buffer-layout-ruling v2, as revised for the TPA defect on hc2000-cpm3-boot).
;
; The block starts with the page-zero BDOS entry: the system builder points
; @MXTPA and the SCB's real-BDOS word at A906, so (0006) names A906 and every
; program's TPA ends at A8FF, below everything the system owns. A906 jumps to
; the BDOS entry at B206; the six bytes before it stand where a BDOS keeps its
; serial number (the CCP's loader copies them).
;
; Region constraint: these pages are inside the M: window (8000-BFFF). M: is
; dormant (no profile with paged RAM runs this system yet); its integration
; must stage every M: transfer through a buffer outside the window.
;
; Sizing (DRI System Guide 3.3):
;   directory/data buffers: one physical sector (PSH=2/PHM=3 => 512 bytes) for
;   the C-F HDDs (all disk I/O is in physical sector units, Table 3-7);
;   BCB: 12 bytes nonbanked, DRV=FF and BUFFAD the only fields that need
;   initial values (3.3.4);
;   CSV: none - C-F are permanently mounted (CKS=8000);
;   ALV: (DSM/4)+2 bytes per drive; ALO/ALI overlay its first two bytes;
;   hash: none - C-F are unhashed (DPH HASH=FFFF): a 2048-byte table per
;   drive would cost the TPA its last 2 KiB (dBASE II needs memory to A400);
;   the banked system keeps the hash tables in bank 0. A: and B: have no
;   buffers: the floppy drives are not part of this system.
;
; C-F share one directory BCB and one data BCB.
; The image builder must load this block before BDOS uses the DPHs.
; CP/M 3.9 (cpm3.layout.inc) puts the block at A600, below its BDOS at AE00,
; and M: (and the tape volume drive) share C-F's buffers and BCBs there.
INCLUDE "cpm3.layout.inc"
ORG BufBase

; The page-zero BDOS entry (A906): serial-number slot, then JP to the BDOS.
TpaTop: DB 0,0,0,0,0,0
    JP SystemEntry

; Directory and data buffers, one physical sector each, shared by C-F.
DirBufCDEF: DEFS 512,0
DataBufCDEF: DEFS 512,0

; BCBs (12 bytes): DRV, REC# (3), WFLG, scratch, TRACK, SECTOR, BUFFAD.
BcbDirCDEF: DB 0xFF      ; DRV: invalid until populated by BDOS
    DEFS 3,0
    DB 0,0               ; WFLG, scratch
    DEFS 4,0             ; TRACK and SECTOR, two bytes each
    DW DirBufCDEF
BcbDataCDEF: DB 0xFF
    DEFS 3,0
    DB 0,0
    DEFS 4,0
    DW DataBufCDEF

; Allocation vectors: C-F (DSM=511 => 129 bytes).
AlvC: DEFS 129,0
AlvD: DEFS 129,0
AlvE: DEFS 129,0
AlvF: DEFS 129,0

; M: uses 128-byte physical records and its own allocation vector; in 3.1
; its own BCBs too. The transfer path stages records through the BIOS's
; MBuffer before mapping the page window.
AlvM:     DEFS 257,0
; A: and B:, the floppies (DSM=351 => 89 bytes each; their DPHs and CSVs are in
; the BIOS, cpm3.bios.asm).
AlvA:     DEFS 89,0
AlvB:     DEFS 89,0
IF SharedMBuffers == 0
DirBufM:  DEFS 128,0
DataBufM: DEFS 128,0
BcbDirM:  DB 0xFF
    DEFS 3,0
    DB 0,0
    DEFS 4,0
    DW DirBufM
BcbDataM: DB 0xFF
    DEFS 3,0
    DB 0,0
    DEFS 4,0
    DW DataBufM
ENDIF
BufEnd:
ASSERT BufEnd <= BdosLoad
