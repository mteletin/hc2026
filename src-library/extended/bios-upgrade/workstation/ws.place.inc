; ===========================================================================
; ws.place.inc -- where the folder shell lives on the full workstation
;
; What it is:  the shell's place on hc2000-v2-full-workstation-v1, whose
;              drives run from the switch above the BDOS: the part that stays
;              sits just below the BDOS, 0xC200-0xC4FF, and (0x0006) points at
;              it; the CCP part is 0xB300-0xC1FF, in the TPA like the stock
;              CCP. Programs run up to 0xC1FF and a .COM loads up to 0xB2FF.
;              The boot hook first sets up the paged drives.
; Builds:      no bytes of its own; included before folders.layout.inc by
;              ws.shell.asm and ws.boot.asm.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
FolderLoad      EQU 0xAC00
FolderTop       EQU 0xCA00
FolderLimit     EQU 0xCD00
FolderBootInit  EQU 1
FolderV2        EQU 1           ; shell v2 (hc2000-v2-system): DIR as ls
FolderCpm3      EQU 0           ; 1: CP/M 3.9's shell, CP/M 3's transient CCP (hc2000-cpm39)
