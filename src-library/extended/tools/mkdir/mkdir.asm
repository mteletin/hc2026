; ===========================================================================
; mkdir.asm -- MKDIR.COM, make a folder
;
; What it is:  a tool of the folder layer (hc2000-cpm-user-folders), as
;              Z-System's MKDIR names a drive and user area: "MKDIR /NAME",
;              or "MKDIR NAME" under the current folder. The name must be
;              new and the folder above it must exist. It takes the lowest
;              user area (1-15) that still has its own name /uN and holds no
;              file. A drive holds 16 folders at most.
; Builds:      MKDIR.COM, onto the utilities disks and the prepared C:, from
;              the FOLDERS body (folders/folders.tool.inc).
; Runs on:     extended HC2000 with the folder resident (SHELL.SYS); loads
;              at ORG 0x0100.
; Interface:   CP/M transient; see folders/folders.tool.inc.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "../../bios-upgrade/folders/folders.layout.inc"
FoldersVerb EQU 1
ORG 0x0100
    INCLUDE "../folders/folders.tool.inc"
