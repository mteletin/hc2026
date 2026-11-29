; ===========================================================================
; rmdir.asm -- RMDIR.COM, remove a folder
;
; What it is:  a tool of the folder layer (hc2000-cpm-user-folders): "RMDIR
;              /NAME", or "RMDIR NAME" under the current folder. The folder
;              must hold no file and have no folder under it; / stays. Its
;              user area gets its own name /uN back and it leaves the search
;              path.
; Builds:      RMDIR.COM, onto the utilities disks and the prepared C:, from
;              the FOLDERS body (folders/folders.tool.inc).
; Runs on:     extended HC2000 with the folder resident (SHELL.SYS); loads
;              at ORG 0x0100.
; Interface:   CP/M transient; see folders/folders.tool.inc.
; Provenance:  house code (hc2000-emu).
; ===========================================================================
    INCLUDE "bdos/1/bdos.inc"
    INCLUDE "../../bios-upgrade/folders/folders.layout.inc"
FoldersVerb EQU 2
ORG 0x0100
    INCLUDE "../folders/folders.tool.inc"
