    ASSERT LIB_DISK_VERSION == 1
; ===========================================================================
; disk.inc -- drives, the BIOS disk entries and the CP/M 2.2 disk tables,
;             version 1
;
; What it is:  the one place a program finds the BIOS jump-table entries it
;              calls for raw disk work (SELDSK, SETTRK, SETSEC, SETDMA, READ,
;              WRITE), the drive numbers and the layout of a disk parameter
;              header and block, instead of each tool keeping 0xD31B and its
;              neighbours.
; Builds:      nothing; EQUs only. INCLUDE it after targets.inc, whose
;              BIOS_BASE places the jump table for the target.
; Runs on:     every target; the extended BIOS keeps the supplied jump table.
; Interface:   CALL BIOS_SELDSK with C = the drive: HL = its DPH, or 0 when
;              the BIOS has no such drive. The other entries as CP/M 2.2
;              defines them (C or BC in, A out).
; Provenance:  house code (hc2000-emu), written for hc2000-asmlib-build-system
;              from the equates mfmt, hdfmt and drvsel each kept.
; ===========================================================================
LIB_DISK_VERSION EQU 1
    ASSERT BIOS_BASE > 0         ; targets.inc comes first

; The BIOS jump table, three bytes an entry
BIOS_BOOT    EQU BIOS_BASE + 0x00
BIOS_WBOOT   EQU BIOS_BASE + 0x03
BIOS_CONST   EQU BIOS_BASE + 0x06
BIOS_CONIN   EQU BIOS_BASE + 0x09
BIOS_CONOUT  EQU BIOS_BASE + 0x0C
BIOS_LIST    EQU BIOS_BASE + 0x0F
BIOS_PUNCH   EQU BIOS_BASE + 0x12
BIOS_READER  EQU BIOS_BASE + 0x15
BIOS_HOME    EQU BIOS_BASE + 0x18
BIOS_SELDSK  EQU BIOS_BASE + 0x1B
BIOS_SETTRK  EQU BIOS_BASE + 0x1E
BIOS_SETSEC  EQU BIOS_BASE + 0x21
BIOS_SETDMA  EQU BIOS_BASE + 0x24
BIOS_READ    EQU BIOS_BASE + 0x27
BIOS_WRITE   EQU BIOS_BASE + 0x2A
BIOS_LISTST  EQU BIOS_BASE + 0x2D
BIOS_SECTRAN EQU BIOS_BASE + 0x30

; Drive numbers as the BIOS and BDOS count them
DRIVE_A      EQU 0
DRIVE_B      EQU 1
DRIVE_C      EQU 2
DRIVE_M      EQU 12      ; the RAM drive of the extended HC2000 with paged RAM

; The disk parameter header (SELDSK's HL), as offsets
DPH_XLT      EQU 0       ; the sector translation table
DPH_DIRBUF   EQU 8       ; the 128-byte directory buffer
DPH_DPB      EQU 10      ; the disk parameter block
DPH_CSV      EQU 12      ; the directory check vector
DPH_ALV      EQU 14      ; the allocation vector

; The disk parameter block, as offsets
DPB_SPT      EQU 0       ; 128-byte records per track
DPB_BSH      EQU 2       ; block shift
DPB_BLM      EQU 3       ; block mask
DPB_EXM      EQU 4       ; extent mask
DPB_DSM      EQU 5       ; the highest block number
DPB_DRM      EQU 7       ; the highest directory entry number
DPB_AL0      EQU 9       ; the directory's blocks, bitmap
DPB_CKS      EQU 11      ; the check vector's size
DPB_OFF      EQU 13      ; reserved tracks
