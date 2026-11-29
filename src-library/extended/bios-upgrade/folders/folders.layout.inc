; ===========================================================================
; folders.layout.inc -- where the folder layer lives, shared by its parts
;
; What it is:  the fixed addresses and offsets of the folder resident
;              (folders.resident.asm, the file SHELL.SYS), its C:-boot hook
;              (folders.boot.asm) and FOLDERS.CFG (hc2000-cpm-user-folders).
; Builds:      no bytes of its own (EQUs only).
; Runs on:     extended HC2000 on CP/M 2.2 with the HDD resident at 0x9000.
; Provenance:  house code (hc2000-emu).
;
; Memory (the place is set per machine, below):
;   FolderLoad..FolderTop-1  the folder CCP. Like the stock CCP it sits in
;                            the TPA: a program may overwrite it, and every
;                            boot and warm boot loads it again.
;   FolderTop..FolderLimit-1 the part that stays: the header, the BDOS
;                            filter (CP/M 3's user-0 fallback) and the
;                            warm-boot step. (0x0006) points at FolderTop.
; SHELL.SYS is the bytes FolderLoad..FolderLimit-1, as one file.
; ===========================================================================

; The program that includes this sets the shell's place first
; (folders.place.inc on the C:-boot machine, ../workstation/ws.place.inc on
; the full workstation): FolderLoad, FolderTop, FolderLimit, and
; FolderBootInit (1 when the boot hook first sets up the workstation's paged
; drives).
;
; The header at FolderTop, by offset. (0x0006) points at it, so a program
; finds the shell through (0x0006), wherever it lives.
FolderHdrBdos   EQU 0x00   ; JP FolderBdos: (0x0006) points here
FolderHdrCcp    EQU 0x03   ; JP CcpEnter, C = user * 16 + drive
FolderHdrWarm   EQU 0x06   ; JP FolderWarm: page zero's 0x0000 jumps here
FolderHdrMagic  EQU 0x09   ; "FOLD", ABI version 1
FolderHdrNext   EQU 0x0E   ; DW: where the next BDOS address goes
FolderHdrWarmPtr EQU 0x10  ; DW: where the previous warm-boot address goes
FolderHdrMap    EQU 0x12   ; DW: the folder map in use (16 x 16 bytes)
FolderHdrPath   EQU 0x14   ; DW: the search path in use (8 bytes)
FolderAbi       EQU 1

; Drive and user across a C: warm boot, which reloads page zero from
; BOOTIMG.000: FolderWarm keeps (0x0004) here with its complement, outside
; every payload region and the loader's scratch, and the boot hook takes it.
FolderStash     EQU 0x2FFE
FolderBatchStash EQU 0x2FFC   ; the SUBMIT batch's place, the same way

; The C:-boot hook, inside payload region R1 (0x0100-0x08FF). The payload
; capture writes it there and points the CCP entry (0xC05C) at it.
FolderHook      EQU 0x0700
FolderHookLimit EQU 0x0900
FolderCcpEntry  EQU 0xC05C

; The console's colours, which the hook sets at every boot: the ROM's attribute
; byte in the video bank (ports C5 video, C7 RAM, as the ROM's console entry
; switches them). The ROM draws a character in the ink colour on the paper,
; as the Spectrum does: 0x44 = bright, ink 4 (green), paper 0 (black).
FolderVideoBank     EQU 0xC5
FolderRamBank       EQU 0xC7
FolderConsoleAttrAt EQU 0xDB0C
FolderConsoleAttr   EQU 0x44

; FOLDERS.CFG, user 0 of a drive: that drive's map and path. Record 0 holds
; "FOLDCFG" and the version, then the path; records 1 and 2 hold the map.
FolderCfgVersion EQU 1
FolderPathLen   EQU 8
FolderMapLen    EQU 256
