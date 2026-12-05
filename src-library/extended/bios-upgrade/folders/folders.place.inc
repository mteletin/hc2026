; ===========================================================================
; folders.place.inc -- where the folder shell lives on the C:-boot machine
;
; What it is:  the shell's place on hc2000-v2-hdd-cboot-v1, where the HDD
;              resident takes 0x9000-0xBCFF (hc2000-cpm-user-folders). The CCP
;              part is 0x7E00-0x8CFF, in the TPA; the part that stays is
;              0x8D00-0x8FFF and (0x0006) points at it.
; Builds:      no bytes of its own; included before folders.layout.inc by
;              folders.resident.asm and folders.boot.asm.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
FolderLoad      EQU 0x7E00
FolderTop       EQU 0x8D00
FolderLimit     EQU 0x9000
FolderBootInit  EQU 0
FolderV2        EQU 0           ; the C:-boot machine keeps the v1 shell
FolderCpm3      EQU 0           ; 1: CP/M 3.9's shell, CP/M 3's transient CCP (hc2000-cpm39)
