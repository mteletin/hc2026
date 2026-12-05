; ===========================================================================
; cpm39.ccp.asm -- CCP.COM of CP/M 3.9: CP/M 2.9's folder shell as CP/M 3's CCP
;
; What it is:  hc2000-cpm39. The shell of CP/M 2.9 (../../../../src-library/
;              extended/bios-upgrade/folders, with FolderCpm3 = 1) as CP/M 3's
;              transient CCP: DRI's program LOADER first (0100h-0419h of DRI's
;              CCP.COM, as DRI's CCP.COM carries it), then at 041Ah the jump
;              to Cpm39Start, which does what CP/M 3 asks of a CCP
;              (cpm39.ccp.inc), says the system's name at a cold start, and
;              enters the folder shell with the person's drive and user.
; Builds:      CCP.COM on CP/M 3.9's C: (tools/Cpm3BootBuilder, through
;              Cpm3SystemBuilder.BuildCpm39Shell), loaded to 0100h by the BOOT
;              block at every boot and warm boot.
; Runs on:     the CP/M 3 workstation (hc2000-v2-cpm3-workstation-v1).
; Provenance:  house code (hc2000-emu) around DRI's LOADER (CP/M 3, 1982).
; ===========================================================================
INCLUDE "cpm3.layout.inc"
INCLUDE "cpm39.layout.inc"
ASSERT CPM39
FolderLoad      EQU 0x041D
FolderTop       EQU 0x0000        ; nothing of the shell stays on 3.9
FolderLimit     EQU 0x0000
FolderBootInit  EQU 0
FolderV2        EQU 1
FolderCpm3      EQU 1
INCLUDE "../../../../src-library/extended/bios-upgrade/folders/folders.layout.inc"

ORG 0x0100
INCBIN "../../../../disks/cpm3/CCP.COM",0,0x031A
ASSERT $ == Cpm3CcpOrigin
    JP Cpm39Start
ASSERT $ == FolderLoad
INCLUDE "../../../../src-library/extended/bios-upgrade/folders/folders.shell.inc"
INCLUDE "cpm39.ccp.inc"

; Cpm39Start: from DRI's loader's first jump, at every boot and warm boot.
Cpm39Start:
    LD SP,CcpStackTop
    CALL Cpm3CcpInit
    LD A,(Cpm3Cold)
    OR A
    JP Z,CcpEnter
; A cold start says the system's name, and drops what a line or a capture
; left before the reset: the page and the pipe's runs outlive it (as CP/M 2.9's
; FolderBootCold).
    PUSH BC
    LD DE,Cpm39Name
    LD C,9
    CALL 5
    LD E,0
    LD C,PipeFunction
    CALL 5
    LD A,0xFE
    LD (0x0081),A
    LD DE,0x0080
    LD C,JobFunction
    CALL 5
    POP BC
    JP CcpEnter
Cpm39Name: DB "CP/M 3.9 (3.1 COMPATIBLE)",13,10,'$'
Cpm39ShellEnd:
; ls's table (folders.ls.inc) above the shell, in the TPA, while a built-in runs.
Cpm3LsTable EQU (Cpm39ShellEnd+0xFF) & 0xFF00
ASSERT Cpm3LsTable+704*16 <= TapeArea
